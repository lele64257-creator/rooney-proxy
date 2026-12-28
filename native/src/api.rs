use crate::model::{flag, hash, parse_nodes, text, Node, SITES};
use anyhow::{anyhow, bail, Context, Result};
use base64::{engine::general_purpose::URL_SAFE_NO_PAD, Engine};
use rand::RngCore;
use reqwest::{
    blocking::{Client, Response},
    header::{COOKIE, ORIGIN, SET_COOKIE},
    redirect::Policy,
};
use serde::{Deserialize, Serialize};
use serde_json::{json, Value};
use std::{
    io::Read,
    sync::{
        atomic::{AtomicBool, Ordering},
        Arc,
    },
    time::{Duration, Instant},
};
use zeroize::{Zeroize, ZeroizeOnDrop};

#[derive(Clone, Serialize, Deserialize, Zeroize, ZeroizeOnDrop)]
pub struct Session {
    pub origin: String,
    pub token: String,
}
#[derive(Clone)]
pub struct Api {
    client: Client,
}
#[derive(Debug)]
pub struct ApiStatus(pub u16);
impl std::fmt::Display for ApiStatus {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "HTTP {}", self.0)
    }
}
impl std::error::Error for ApiStatus {}
fn random() -> String {
    let mut data = [0u8; 32];
    rand::thread_rng().fill_bytes(&mut data);
    URL_SAFE_NO_PAD.encode(data)
}
fn allowed(origin: &str) -> Result<()> {
    if !SITES.contains(&origin) {
        bail!("登录服务地址无效")
    };
    Ok(())
}
impl Api {
    pub fn new() -> Result<Self> {
        Ok(Self {
            client: Client::builder()
                .no_proxy()
                .redirect(Policy::none())
                .connect_timeout(Duration::from_secs(8))
                .timeout(Duration::from_secs(25))
                .user_agent("RooneyProxyNative/1 RooneyProxyDesktop/1")
                .build()?,
        })
    }
    fn read(mut r: Response, limit: u64) -> Result<Vec<u8>> {
        if r.content_length().is_some_and(|n| n > limit) {
            bail!("服务响应过大")
        }
        let mut bytes = vec![];
        (&mut r).take(limit + 1).read_to_end(&mut bytes)?;
        if bytes.len() as u64 > limit {
            bail!("服务响应过大")
        };
        Ok(bytes)
    }
    pub fn json(
        &self,
        origin: &str,
        token: Option<&str>,
        path: &str,
        body: Option<Value>,
    ) -> Result<Value> {
        allowed(origin)?;
        let base = path.split('?').next().unwrap_or("");
        if ![
            "me",
            "usage",
            "nodes",
            "catalog",
            "orders",
            "purchase",
            "traffic/purchase",
            "orders/report",
            "orders/cancel",
            "logout",
            "client-version",
            "client/native-version",
            "client/auth/start",
            "client/auth/token",
        ]
        .contains(&base)
            || path.contains(['\r', '\n', '#'])
        {
            bail!("无效的客户端接口")
        }
        let mut req = if let Some(body) = body {
            self.client
                .post(format!("{origin}/api/{path}"))
                .header(ORIGIN, origin)
                .json(&body)
        } else {
            self.client.get(format!("{origin}/api/{path}"))
        };
        if let Some(token) = token {
            req = req.header(COOKIE, format!("__Host-best_user={token}"));
        }
        let r = req
            .send()
            .context("网络请求未完成；订单操作请先查看订单，避免重复提交")?;
        let status = r.status().as_u16();
        let content = r
            .headers()
            .get("content-type")
            .and_then(|x| x.to_str().ok())
            .unwrap_or("")
            .to_owned();
        if status == 401 {
            return Err(ApiStatus(status).into());
        }
        let bytes = Self::read(r, 4 * 1024 * 1024)?;
        if !content.starts_with("application/json") {
            return Err(ApiStatus(status).into());
        }
        let result: Value = serde_json::from_slice(&bytes).context("服务返回的数据无法解析")?;
        if !(200..300).contains(&status) {
            if status == 403 || status == 404 || status == 429 {
                return Err(ApiStatus(status).into());
            }
            bail!("{}", result["error"].as_str().unwrap_or("请求未完成"));
        }
        Ok(result)
    }
    pub fn get(&self, s: &Session, path: &str) -> Result<Value> {
        self.json(&s.origin, Some(&s.token), path, None)
    }
    pub fn post(&self, s: &Session, path: &str, value: Value) -> Result<Value> {
        self.json(&s.origin, Some(&s.token), path, Some(value))
    }
    pub fn authorize(
        &self,
        cancel: &Arc<AtomicBool>,
        mut notice: impl FnMut(String),
    ) -> Result<Session> {
        let verifier = random();
        let challenge = URL_SAFE_NO_PAD.encode(sha2::Sha256::digest(verifier.as_bytes()));
        let device = self
            .json(
                SITES[0],
                None,
                "client/auth/start",
                Some(json!({"code_challenge":challenge,"code_challenge_method":"S256"})),
            )
            .map_err(|e| {
                if e.downcast_ref::<ApiStatus>().is_some_and(|s| s.0 == 404) {
                    anyhow!("服务器尚未安装原生客户端登录补丁，请先部署配套授权接口")
                } else {
                    e
                }
            })?;
        let device_code = device["device_code"]
            .as_str()
            .context("登录授权响应缺少设备凭据")?
            .to_owned();
        let request_id = device["request_id"]
            .as_str()
            .context("登录授权响应缺少编号")?
            .to_owned();
        let uri = device["verification_uri"]
            .as_str()
            .context("登录授权地址缺失")?;
        let parsed = url::Url::parse(uri)?;
        if !SITES
            .iter()
            .any(|s| uri.starts_with(&format!("{s}/client/authorize?")))
            || parsed.username() != ""
            || parsed.password().is_some()
        {
            bail!("登录授权地址无效")
        }
        open::that(uri)?;
        notice(format!(
            "请在系统浏览器登录并确认授权，核对代码 {}。",
            text(&device, "user_code")
        ));
        let deadline = Instant::now() + Duration::from_secs(300);
        let mut origin = SITES[0].to_owned();
        while Instant::now() < deadline && !cancel.load(Ordering::Relaxed) {
            for _ in 0..15 {
                if cancel.load(Ordering::Relaxed) {
                    bail!("已取消登录")
                };
                std::thread::sleep(Duration::from_millis(200));
            }
            let response=self.client.post(format!("{origin}/api/client/auth/token")).header(ORIGIN,&origin).json(&json!({"request_id":request_id,"device_code":device_code,"code_verifier":verifier})).send()?;
            if cancel.load(Ordering::Relaxed) {
                bail!("已取消登录");
            }
            let status = response.status().as_u16();
            let cookie = response
                .headers()
                .get_all(SET_COOKIE)
                .iter()
                .filter_map(|v| v.to_str().ok())
                .find_map(|v| {
                    v.split(';')
                        .next()?
                        .strip_prefix("__Host-best_user=")
                        .map(str::to_owned)
                });
            let value: Value = serde_json::from_slice(&Self::read(response, 16384)?)?;
            if status == 202 {
                continue;
            }
            if status != 200 {
                bail!("登录授权失效，请重新登录")
            }
            if let Some(next) = value["origin"].as_str() {
                allowed(next)?;
                origin = next.to_owned();
            }
            if value["status"] == "approved" {
                continue;
            }
            if value["status"] == "complete" {
                let token = cookie.context("登录授权未返回安全会话")?;
                if !regex::Regex::new(r"^rp\.[A-Za-z0-9_-]{43}$")?.is_match(&token) {
                    bail!("登录会话格式无效")
                }
                let session = Session { origin, token };
                self.get(&session, "me")?;
                if cancel.load(Ordering::Relaxed) {
                    bail!("已取消登录");
                }
                return Ok(session);
            }
        }
        bail!("登录等待结束，请重新开始")
    }
    pub fn subscription(&self, url: &str) -> Result<String> {
        let uri = url::Url::parse(url)?;
        let host = uri.host_str().unwrap_or("");
        if uri.scheme() != "https"
            || !uri.username().is_empty()
            || uri.password().is_some()
            || uri.fragment().is_some()
            || !host.ends_with(".rooney1225.win")
        {
            bail!("订阅服务地址无效")
        }
        let r = self.client.get(uri).send()?;
        if r.status() != 200 {
            bail!("订阅暂不可用")
        }
        let raw = String::from_utf8(Self::read(r, 2 * 1024 * 1024)?)?;
        if raw.trim_start().starts_with('<') {
            bail!("订阅返回了网页内容")
        };
        Ok(raw)
    }
    pub fn nodes(&self, s: &Session, member: &Value) -> Result<Vec<Node>> {
        let links = self.get(s, "nodes")?;
        let mut nodes = Vec::new();
        if let Some(url) = links["clash_url"].as_str().filter(|s| !s.is_empty()) {
            nodes.extend(parse_nodes(&self.subscription(url)?, None)?)
        } else if links["state"] != "inactive" {
            bail!("订阅地址暂不可用")
        }
        for row in member["untimed"].as_array().into_iter().flatten() {
            let pool = match row["pool"].as_str() {
                Some("ordinary") => "untimed-ordinary",
                Some("residential") => "untimed-home",
                _ => bail!("不计时账户类型异常"),
            };
            let url = row["url"].as_str().context("不计时订阅地址缺失")?;
            let mut info = url::Url::parse(url)?;
            info.query_pairs_mut().append_pair("format", "info");
            let metadata: Value = serde_json::from_str(&self.subscription(info.as_str())?)?;
            let clash = metadata["subClashUrl"]
                .as_str()
                .context("不计时 Clash 地址缺失")?;
            let a = url::Url::parse(url)?;
            let b = url::Url::parse(clash)?;
            if a.origin() != b.origin()
                || a.path_segments().and_then(|s| s.last())
                    != b.path_segments().and_then(|s| s.last())
            {
                bail!("不计时订阅身份不匹配")
            }
            nodes.extend(parse_nodes(&self.subscription(clash)?, Some(pool))?);
        }
        Ok(nodes)
    }
    pub fn native_version(&self) -> Result<Value> {
        self.json(SITES[0], None, "client/native-version", None)
    }
    pub fn download_update(&self, s: &Session, meta: &Value) -> Result<std::path::PathBuf> {
        let version = meta["version"].as_str().context("更新版本无效")?;
        let sha = meta["sha256"].as_str().context("更新校验值缺失")?;
        if !regex::Regex::new(r"^\d{1,5}\.\d{1,5}\.\d{1,5}$")?.is_match(version)
            || !regex::Regex::new("^[a-f0-9]{64}$")?.is_match(sha)
        {
            bail!("更新信息无效")
        }
        let size = meta["size"]
            .as_u64()
            .filter(|n| *n >= 1024 && *n <= 128 * 1024 * 1024)
            .context("更新大小无效")?;
        let r = self
            .client
            .get(format!("{}/api/client/native-download", s.origin))
            .header(COOKIE, format!("__Host-best_user={}", s.token))
            .send()?;
        if r.status() != 200 {
            bail!("更新下载失败，请重新登录后重试")
        }
        let bytes = Self::read(r, 128 * 1024 * 1024)?;
        if bytes.len() as u64 != size || hash(&bytes) != sha || !bytes.starts_with(b"MZ") {
            bail!("更新完整性校验失败")
        }
        let path = crate::storage::root()
            .join("updates")
            .join(format!("RooneyProxyNative-Setup-{version}.exe"));
        crate::storage::atomic(&path, &bytes)?;
        #[cfg(windows)]
        std::fs::write(
            format!("{}:Zone.Identifier", path.display()),
            "[ZoneTransfer]\r\nZoneId=3\r\n",
        )?;
        Ok(path)
    }
}
use sha2::Digest;

#[derive(Clone)]
pub struct Product {
    pub title: String,
    pub pool: String,
    pub kind: String,
    pub value: Value,
    pub available: bool,
}
pub fn products(catalog: &Value, orders: &Value) -> Vec<Product> {
    let mut out = vec![];
    for pool in ["ordinary", "residential"] {
        let title = if pool == "ordinary" {
            "普通"
        } else {
            "家宽 IP"
        };
        let mut available = false;
        for row in catalog["plans"]
            .as_array()
            .into_iter()
            .flatten()
            .filter(|v| v["pool"] == pool)
        {
            available |= flag(row, "available");
            out.push(Product {
                title: format!("{title} · {}", text(row, "name")),
                pool: pool.into(),
                kind: "plan".into(),
                value: row.clone(),
                available: flag(row, "available") && orders["scheduled_by_pool"][pool].is_null(),
            });
        }
        if available {
            out.push(Product {
                title: format!("{title} · 当期流量加购"),
                pool: pool.into(),
                kind: "traffic".into(),
                value: json!({"price":catalog["traffic_prices"][pool]}),
                available: true,
            });
        }
        if flag(&catalog["untimed"][pool], "enabled") {
            out.push(Product {
                title: format!("{title} · 不计时流量"),
                pool: pool.into(),
                kind: "untimed".into(),
                value: catalog["untimed"][pool].clone(),
                available: true,
            });
        }
    }
    out
}
