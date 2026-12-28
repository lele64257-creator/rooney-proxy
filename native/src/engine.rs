use crate::{
    model::{self, Node, Preferences},
    platform,
};
use anyhow::{bail, Context, Result};
use serde_json::{json, Value};
use std::{
    collections::VecDeque,
    fs,
    io::{BufRead, BufReader, Read, Write},
    net::{Ipv4Addr, SocketAddr, TcpListener, TcpStream},
    path::{Path, PathBuf},
    process::{Child, Stdio},
    sync::{
        atomic::{AtomicBool, Ordering},
        Arc, Mutex,
    },
    time::{Duration, Instant},
};

#[derive(Clone, Default)]
pub struct Logs(Arc<Mutex<VecDeque<String>>>);
impl Logs {
    pub fn note(&self, kind: &str, message: &str) {
        let mut q = self.0.lock().unwrap();
        q.push_back(format!(
            "{} {kind} {message}",
            chrono::Local::now().format("%H:%M:%S")
        ));
        while q.len() > 200 {
            q.pop_front();
        }
    }
    pub fn text(&self) -> String {
        self.0
            .lock()
            .unwrap()
            .iter()
            .cloned()
            .collect::<Vec<_>>()
            .join("\n")
    }
}
pub fn core_issue(line: &str) -> &'static str {
    let s = line.to_ascii_lowercase();
    if s.contains("authentication") || s.contains("invalid user") {
        "节点认证错误"
    } else if s.contains("address already in use") {
        "本地端口被占用"
    } else if s.contains("wintun") || s.contains("create tun") {
        "TUN 网卡或权限错误"
    } else if s.contains("certificate") || s.contains("handshake") {
        "握手或证书错误"
    } else if s.contains("timeout") || s.contains("deadline") {
        "节点连接或 DNS 超时"
    } else {
        "内核报告连接错误"
    }
}
fn core_path() -> Result<PathBuf> {
    let root = crate::storage::root();
    fs::create_dir_all(&root)?;
    let exe = root.join(format!("mihomo-{}.exe", model::CORE_VERSION));
    if exe.exists() && model::hash(&fs::read(&exe)?) == model::CORE_EXE_SHA {
        return Ok(exe);
    }
    let zip = std::env::current_exe()?
        .parent()
        .context("安装目录无效")?
        .join("Mihomo.zip");
    let bytes = fs::read(zip).context("安装包缺少离线 Mihomo，请重新安装")?;
    if model::hash(&bytes) != model::CORE_ZIP_SHA {
        bail!("内置 Mihomo 压缩包校验失败")
    }
    let mut archive = zip::ZipArchive::new(std::io::Cursor::new(bytes))?;
    let mut entry = archive.by_name("mihomo-windows-amd64-compatible.exe")?;
    if entry.size() > 80 * 1024 * 1024 {
        bail!("内核大小异常")
    }
    let mut result = Vec::new();
    entry.read_to_end(&mut result)?;
    if model::hash(&result) != model::CORE_EXE_SHA {
        bail!("Mihomo 内核校验失败")
    }
    crate::storage::atomic(&exe, &result)?;
    Ok(exe)
}
pub fn check_port(port: u16) -> Result<()> {
    if port == 0 {
        bail!("端口应为 1 到 65535")
    };
    TcpListener::bind((Ipv4Addr::LOCALHOST, port)).context("端口不可用或已被占用")?;
    Ok(())
}
fn free_port() -> Result<u16> {
    Ok(TcpListener::bind((Ipv4Addr::LOCALHOST, 0))?
        .local_addr()?
        .port())
}
struct TempConfig(PathBuf);
impl TempConfig {
    fn new(dir: &Path, value: &Value) -> Result<Self> {
        let p = dir.join(format!("runtime-{:016x}.json", rand::random::<u64>()));
        crate::storage::atomic(&p, &serde_json::to_vec(value)?)?;
        Ok(Self(p))
    }
}
impl Drop for TempConfig {
    fn drop(&mut self) {
        let _ = fs::remove_file(&self.0);
    }
}
struct ManagedChild {
    child: Child,
    _job: platform::Job,
}
impl ManagedChild {
    fn spawn(exe: &Path, dir: &Path, config: &Path, logs: Logs) -> Result<Self> {
        let job = platform::Job::new()?;
        let mut child = platform::command(exe)
            .args(["-d"])
            .arg(dir)
            .arg("-f")
            .arg(config)
            .stdout(Stdio::piped())
            .stderr(Stdio::piped())
            .spawn()?;
        if let Err(e) = job.assign(&child) {
            let _ = child.kill();
            let _ = child.wait();
            return Err(e);
        }
        for stream in [
            child
                .stdout
                .take()
                .map(|s| Box::new(s) as Box<dyn Read + Send>),
            child
                .stderr
                .take()
                .map(|s| Box::new(s) as Box<dyn Read + Send>),
        ]
        .into_iter()
        .flatten()
        {
            let logger = logs.clone();
            std::thread::spawn(move || {
                let mut reader = BufReader::new(stream);
                let mut line = Vec::new();
                loop {
                    line.clear();
                    match reader.by_ref().take(16384).read_until(b'\n', &mut line) {
                        Ok(0) | Err(_) => break,
                        _ => {
                            let text = String::from_utf8_lossy(&line).to_ascii_lowercase();
                            if ["error", "failed", "fatal", "denied"]
                                .iter()
                                .any(|k| text.contains(k))
                            {
                                logger.note("core", core_issue(&text));
                            }
                        }
                    }
                }
            });
        }
        Ok(Self { child, _job: job })
    }
    fn alive(&mut self) -> bool {
        matches!(self.child.try_wait(), Ok(None))
    }
}
impl Drop for ManagedChild {
    fn drop(&mut self) {
        let _ = self.child.kill();
        let _ = self.child.wait();
    }
}
pub struct Runtime {
    child: Option<ManagedChild>,
    pub logs: Logs,
}
impl Runtime {
    pub fn new(logs: Logs) -> Self {
        Self { child: None, logs }
    }
    pub fn active(&mut self) -> bool {
        self.child.as_mut().is_some_and(|p| p.alive())
    }
    pub fn stop(&mut self) -> Result<()> {
        let restore = platform::restore_proxy(None);
        self.child = None;
        self.logs.note("connection", "已断开，内核退出");
        restore
    }
    pub fn start(&mut self, p: &Preferences, node: &Node, cancel: &Arc<AtomicBool>) -> Result<()> {
        #[cfg(not(windows))]
        {
            let _ = (p, node, cancel);
            bail!("代理连接仅支持 Windows；当前平台仅用于界面与单元测试")
        }
        #[cfg(windows)]
        {
            self.stop()?;
            check_port(p.port)?;
            if p.tun && !platform::is_admin() {
                bail!("TUN 需要管理员权限，请从托盘退出后以管理员身份运行")
            }
            if p.tun {
                let wait = Instant::now() + Duration::from_secs(4);
                while platform::tun_up() && Instant::now() < wait {
                    if cancel.load(Ordering::Relaxed) {
                        bail!("已取消连接")
                    };
                    std::thread::sleep(Duration::from_millis(100));
                }
                if platform::tun_up() {
                    bail!("RooneyProxy 虚拟网卡仍被占用，请退出其他代理")
                }
            }
            let exe = core_path()?;
            let dir = crate::storage::root();
            let config = TempConfig::new(&dir, &model::configuration(p, node)?)?;
            let logs = self.logs.clone();
            let mut preflight = ManagedChild::spawn(&exe, &dir, &config.0, logs.clone())?;
            // Stop the temporary child above immediately; validation uses -t without binding ports.
            drop(preflight);
            let mut command = platform::command(&exe);
            command
                .arg("-t")
                .arg("-d")
                .arg(&dir)
                .arg("-f")
                .arg(&config.0)
                .stdout(Stdio::null())
                .stderr(Stdio::null());
            let job = platform::Job::new()?;
            let mut validation = command.spawn()?;
            if let Err(e) = job.assign(&validation) {
                let _ = validation.kill();
                let _ = validation.wait();
                return Err(e);
            }
            let deadline = Instant::now() + Duration::from_secs(12);
            loop {
                if cancel.load(Ordering::Relaxed) || Instant::now() > deadline {
                    let _ = validation.kill();
                    let _ = validation.wait();
                    bail!("内核配置检查已取消或超时")
                }
                if let Some(status) = validation.try_wait()? {
                    if !status.success() {
                        bail!("Mihomo 拒绝了节点配置，请刷新节点并查看日志")
                    };
                    break;
                }
                std::thread::sleep(Duration::from_millis(50));
            }
            self.child = Some(ManagedChild::spawn(&exe, &dir, &config.0, logs)?);
            let deadline = Instant::now() + Duration::from_secs(45);
            while Instant::now() < deadline && self.active() {
                if cancel.load(Ordering::Relaxed) {
                    self.stop()?;
                    bail!("已取消连接")
                }
                if (!p.tun || platform::tun_up())
                    && TcpStream::connect_timeout(
                        &SocketAddr::from((Ipv4Addr::LOCALHOST, p.port)),
                        Duration::from_millis(200),
                    )
                    .is_ok()
                {
                    if p.system_proxy {
                        if let Err(e) = platform::enable_proxy(p.port) {
                            let _ = self.stop();
                            return Err(e);
                        }
                    }
                    self.logs.note("connection", "内核监听就绪，代理已启动");
                    return Ok(());
                }
                std::thread::sleep(Duration::from_millis(150));
            }
            let _ = self.stop();
            bail!("内核提前退出或监听超时，请查看日志")
        }
    }
}
impl Drop for Runtime {
    fn drop(&mut self) {
        let _ = self.stop();
    }
}
pub fn probe(port: u16, cancel: &Arc<AtomicBool>) -> Result<()> {
    let client = reqwest::blocking::Client::builder()
        .no_proxy()
        .proxy(reqwest::Proxy::all(format!("http://127.0.0.1:{port}"))?)
        .redirect(reqwest::redirect::Policy::none())
        .timeout(Duration::from_secs(7))
        .build()?;
    for endpoint in [
        "https://www.gstatic.com/generate_204",
        "https://cp.cloudflare.com/generate_204",
    ] {
        if cancel.load(Ordering::Relaxed) {
            bail!("已取消检测")
        }
        if client.get(endpoint).send().is_ok_and(|r| r.status() == 204) {
            return Ok(());
        }
    }
    bail!("内核运行中，但节点连接验证失败，请尝试其他节点并查看日志")
}
pub fn delays(
    nodes: &[Node],
    cancel: &Arc<AtomicBool>,
    logs: Logs,
    mut update: impl FnMut(usize, i32, String),
) -> Result<()> {
    #[cfg(not(windows))]
    {
        let _ = (nodes, cancel, logs, &mut update);
        bail!("节点测速需在 Windows 运行")
    }
    #[cfg(windows)]
    {
        let port = free_port()?;
        let secret = format!("{:032x}", rand::random::<u128>());
        let dir = crate::storage::root().join(format!("probe-{:016x}", rand::random::<u64>()));
        fs::create_dir_all(&dir)?;
        let result = (|| -> Result<()> {
            let proxies: Vec<_> = nodes
                .iter()
                .enumerate()
                .map(|(i, n)| {
                    let mut p = n.config.clone();
                    p["name"] = json!(format!("probe-{i}"));
                    p
                })
                .collect();
            let config = TempConfig::new(
                &dir,
                &json!({"mixed-port":0,"allow-lan":false,"ipv6":false,"mode":"rule","unified-delay":true,"external-controller":format!("127.0.0.1:{port}"),"secret":secret,"proxies":proxies,"rules":["MATCH,DIRECT"],"tun":{"enable":false},"dns":{"enable":false}}),
            )?;
            let mut child = ManagedChild::spawn(&core_path()?, &dir, &config.0, logs.clone())?;
            let http = reqwest::blocking::Client::builder()
                .no_proxy()
                .timeout(Duration::from_millis(6500))
                .build()?;
            let url = format!("http://127.0.0.1:{port}");
            let mut ready = false;
            for _ in 0..80 {
                if cancel.load(Ordering::Relaxed) {
                    return Ok(());
                }
                if !child.alive() {
                    break;
                }
                if http
                    .get(format!("{url}/version"))
                    .bearer_auth(&secret)
                    .timeout(Duration::from_millis(500))
                    .send()
                    .is_ok_and(|r| r.status() == 200)
                {
                    ready = true;
                    break;
                }
                std::thread::sleep(Duration::from_millis(100));
            }
            if !ready {
                bail!("测速内核未就绪")
            }
            drop(config);
            for (i, _) in nodes.iter().enumerate() {
                if cancel.load(Ordering::Relaxed) {
                    break;
                }
                let result = http
                    .get(format!("{url}/proxies/probe-{i}/delay"))
                    .bearer_auth(&secret)
                    .query(&[
                        ("timeout", "5000"),
                        ("expected", "204"),
                        ("url", "https://www.gstatic.com/generate_204"),
                    ])
                    .send();
                let delay = result
                    .ok()
                    .filter(|r| r.status().is_success())
                    .and_then(|r| r.json::<Value>().ok())
                    .and_then(|v| v["delay"].as_i64())
                    .filter(|v| *v >= 0)
                    .map(|n| n as i32)
                    .unwrap_or(-1);
                if cancel.load(Ordering::Relaxed) {
                    break;
                }
                logs.note(
                    "test",
                    &format!(
                        "节点 {} {}",
                        i + 1,
                        if delay < 0 {
                            "timeout".into()
                        } else {
                            format!("{delay} ms")
                        }
                    ),
                );
                update(
                    i,
                    delay,
                    if delay < 0 {
                        "timeout".into()
                    } else {
                        String::new()
                    },
                );
            }
            Ok(())
        })();
        let _ = fs::remove_dir_all(dir);
        result
    }
}
