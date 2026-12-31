use crate::{
    api::{Api, ApiStatus, Product, Session},
    engine::{self, Logs, Runtime},
    model::{self, flag, number, text, Cached, Node, Preferences},
    platform, storage,
};
use anyhow::{bail, Context, Result};
use serde_json::{json, Value};
use std::{
    sync::{
        atomic::{AtomicBool, Ordering},
        mpsc, Arc, Mutex,
    },
    time::{Duration, Instant},
};

#[derive(Clone, Default)]
pub struct View {
    pub prefs: Preferences,
    pub busy: bool,
    pub connected: bool,
    pub signed_in: bool,
    pub message: String,
    pub email: String,
    pub usage: String,
    pub ordinary_left: f32,
    pub home_left: f32,
    pub ordinary_total: f64,
    pub ordinary_remaining: f64,
    pub home_total: f64,
    pub home_remaining: f64,
    pub expiry: String,
    pub nodes: Vec<Node>,
    pub delays: Vec<Option<i32>>,
    pub products: Vec<Product>,
    pub orders: Vec<Value>,
    pub checkout: Option<String>,
    pub order: Option<Value>,
    pub qr: Vec<u8>,
    pub logs: String,
    pub order_page: i32,
    pub more_orders: bool,
}
#[derive(Clone, Default)]
pub struct Action {
    pub name: String,
    pub value: String,
    pub qty: i32,
    pub coupon: String,
    pub ack: String,
    pub payment_time: String,
    pub confirm: bool,
}
pub type Paint = Arc<dyn Fn(View) + Send + Sync>;
pub struct App {
    api: Api,
    pub prefs: Preferences,
    session: Option<Session>,
    cache: Option<Cached>,
    nodes: Vec<Node>,
    delays: Vec<Option<i32>>,
    products: Vec<Product>,
    orders: Vec<Value>,
    checkout: Option<usize>,
    purchase_id: String,
    order: Option<Value>,
    qr: Vec<u8>,
    message: String,
    runtime: Arc<Mutex<Runtime>>,
    cancel: Arc<AtomicBool>,
    logs: Logs,
    paint: Paint,
    busy: bool,
    resume: Option<Node>,
    next_sync: Instant,
    update: Option<Value>,
    initial_update: Option<mpsc::Receiver<Value>>,
    last_logs: String,
    was_connected: bool,
    order_page: i32,
    more_orders: bool,
}
impl App {
    pub fn new(
        runtime: Arc<Mutex<Runtime>>,
        cancel: Arc<AtomicBool>,
        logs: Logs,
        paint: Paint,
    ) -> Result<Self> {
        let mut prefs = storage::load::<Preferences>("preferences").unwrap_or_default();
        if prefs.validate().is_err() {
            prefs = Preferences::default()
        }
        let session = storage::load::<Session>("session")
            .ok()
            .filter(|s| model::SITES.contains(&s.origin.as_str()));
        let cache = storage::load::<Cached>("nodecache")
            .ok()
            .filter(|c| c.valid() && session.as_ref().is_some_and(|s| s.origin == c.origin));
        let nodes = cache.as_ref().map(|c| c.nodes.clone()).unwrap_or_default();
        let delays = vec![None; nodes.len()];
        Ok(Self {
            api: Api::new()?,
            prefs,
            session,
            cache,
            nodes,
            delays,
            products: vec![],
            orders: vec![],
            checkout: None,
            purchase_id: String::new(),
            order: None,
            qr: vec![],
            message: String::new(),
            runtime,
            cancel,
            logs,
            paint,
            busy: false,
            resume: None,
            next_sync: Instant::now(),
            update: None,
            initial_update: None,
            last_logs: String::new(),
            was_connected: false,
            order_page: 0,
            more_orders: false,
        })
    }
    pub fn emit(&self) {
        let mut usage = String::new();
        let mut ordinary_left = 0.0;
        let mut home_left = 0.0;
        let (mut ordinary_total, mut ordinary_remaining, mut home_total, mut home_remaining) =
            (0.0, 0.0, 0.0, 0.0);
        let mut expiry = "暂无月套餐到期时间".to_owned();
        if let Some(c) = &self.cache {
            if c.usage.is_null() {
                usage = "流量数据暂不可用，请刷新账号资料。".into();
            }
            let total = number(&c.usage["total"]);
            let used = number(&c.usage["used"]);
            ordinary_total = total;
            ordinary_remaining = (total - used).max(0.0);
            ordinary_left = if total > 0.0 {
                ((total - used) / total).clamp(0.0, 1.0)
            } else {
                0.0
            };
            if !c.usage.is_null() {
                usage = format!(
                    "普通：已用 {:.2} GB / 总量 {:.2} GB",
                    used / 1073741824.0,
                    total / 1073741824.0
                );
            }
            let h = &c.usage["residential"];
            let hu = number(&h["used"]);
            let hl = number(&h["remaining"]);
            home_total = hu + hl;
            home_remaining = hl;
            if hu + hl > 0.0 {
                home_left = (hl / (hu + hl)).clamp(0.0, 1.0);
                usage += &format!(
                    "\n家宽：已用 {:.2} GB / 剩余 {:.2} GB",
                    hu / 1073741824.0,
                    hl / 1073741824.0
                );
            }
            for b in c.member["untimed"].as_array().into_iter().flatten() {
                usage += &format!(
                    "\n不计时{}：剩余 {:.2} GB",
                    if b["pool"] == "ordinary" {
                        "普通"
                    } else {
                        "家宽"
                    },
                    number(&b["remaining"]) / 1073741824.0
                );
            }
            if let Some(exp) = c.member["expires_at"].as_i64().filter(|v| *v > 0) {
                if let Some(t) = chrono::DateTime::from_timestamp(exp, 0) {
                    expiry = format!(
                        "{}（香港时间）",
                        t.with_timezone(&chrono::FixedOffset::east_opt(8 * 3600).unwrap())
                            .format("%Y-%m-%d %H:%M")
                    );
                    usage += &format!(
                        "\n月套餐到期：{}（香港时间）",
                        t.with_timezone(&chrono::FixedOffset::east_opt(8 * 3600).unwrap())
                            .format("%Y-%m-%d %H:%M")
                    );
                }
            }
        }
        let selected = self.prefs.selected.clone();
        let connected = self.runtime.lock().unwrap().active();
        let mut prefs = self.prefs.clone();
        prefs.selected = selected;
        (self.paint)(View {
            prefs,
            busy: self.busy,
            connected,
            signed_in: self.session.is_some(),
            message: self.message.clone(),
            email: self
                .cache
                .as_ref()
                .map(|c| c.email.clone())
                .unwrap_or_else(|| "尚未登录".into()),
            usage,
            ordinary_left: ordinary_left as f32,
            home_left: home_left as f32,
            ordinary_total,
            ordinary_remaining,
            home_total,
            home_remaining,
            expiry,
            nodes: self.nodes.clone(),
            delays: self.delays.clone(),
            products: if self.orders.is_empty() {
                self.products.clone()
            } else {
                vec![]
            },
            orders: self.orders.clone(),
            checkout: self.checkout.and_then(|i| self.products.get(i)).map(|p| {
                format!(
                    "{} · ¥{}（单价，最终金额以订单为准）",
                    p.title,
                    text(&p.value, "price")
                )
            }),
            order: self.order.clone(),
            qr: self.qr.clone(),
            logs: self.logs.text(),
            order_page: self.order_page,
            more_orders: self.more_orders,
        });
    }
    fn session(&self) -> Result<&Session> {
        self.session.as_ref().context("请先登录")
    }
    fn fresh(&self) -> bool {
        self.cache.as_ref().is_some_and(Cached::valid)
    }
    fn active(&self) -> bool {
        self.runtime.lock().unwrap().active()
    }
    fn selected(&self) -> Option<usize> {
        self.nodes
            .iter()
            .position(|n| n.key() == self.prefs.selected)
    }
    fn persist(&self) -> Result<()> {
        self.prefs.validate()?;
        storage::save("preferences", &self.prefs)
    }
    fn clear_session(&mut self) {
        let _ = self.runtime.lock().unwrap().stop();
        self.session = None;
        self.cache = None;
        self.nodes.clear();
        self.delays.clear();
        self.products.clear();
        self.orders.clear();
        self.order = None;
        self.checkout = None;
        self.qr.clear();
        self.resume = None;
        self.prefs.selected.clear();
        storage::clear("session");
        storage::clear("nodecache");
        let _ = self.persist();
    }
    fn sync(&mut self) -> Result<()> {
        let s = self.session()?.clone();
        let member = self.api.get(&s, "me")?;
        let email = member["email"].as_str().context("账户资料异常")?.to_owned();
        if self.cache.as_ref().is_some_and(|c| c.email != email) {
            self.runtime.lock().unwrap().stop()?;
            self.nodes.clear();
            self.prefs.selected.clear();
        }
        let usage = match self.api.get(&s, "usage") {
            Ok(v) => v,
            Err(e) if e.downcast_ref::<ApiStatus>().is_some_and(|s| s.0 == 401) => return Err(e),
            Err(_) => self
                .cache
                .as_ref()
                .filter(|c| c.email == email)
                .map(|c| c.usage.clone())
                .unwrap_or(Value::Null),
        };
        let new = self.api.nodes(&s, &member)?;
        let old = self
            .resume
            .clone()
            .or_else(|| self.selected().and_then(|i| self.nodes.get(i).cloned()));
        let exact = old
            .as_ref()
            .and_then(|o| new.iter().position(|n| n.same_endpoint(o)));
        let lost = old.is_some() && exact.is_none();
        let was_active = self.active();
        let chosen = exact
            .or_else(|| old.as_ref().and_then(|o| model::replacement(&new, o)))
            .or(if old.is_none() && !new.is_empty() {
                Some(0)
            } else {
                None
            });
        if lost && was_active {
            self.runtime.lock().unwrap().stop()?;
        }
        let reconnect = (was_active && lost) || self.resume.is_some();
        self.resume = None;
        self.nodes = new;
        self.delays = vec![None; self.nodes.len()];
        self.prefs.selected = chosen.map(|i| self.nodes[i].key()).unwrap_or_default();
        self.cache = Some(Cached {
            verified_at: model::now(),
            email,
            origin: s.origin.clone(),
            nodes: self.nodes.clone(),
            member,
            usage,
        });
        storage::save("nodecache", self.cache.as_ref().unwrap())?;
        self.persist()?;
        self.next_sync = Instant::now() + Duration::from_secs(86400);
        if reconnect && chosen.is_some() {
            self.connect_to(chosen.unwrap())?
        } else if lost && chosen.is_none() {
            self.message = "原流量池无可用节点，已断开，请重新选择。".into()
        } else {
            self.message = "资料和订阅已更新。".into()
        }
        Ok(())
    }
    fn connect_to(&mut self, index: usize) -> Result<()> {
        if !self.fresh() {
            bail!("订阅缓存已过期，请先刷新订阅")
        }
        let node = self.nodes.get(index).context("没有可用节点")?.clone();
        self.prefs.selected = node.key();
        self.persist()?;
        self.runtime
            .lock()
            .unwrap()
            .start(&self.prefs, &node, &self.cancel)?;
        self.message = "代理中，正在验证节点连接…".into();
        self.emit();
        let probe = engine::probe(self.prefs.port, &self.cancel);
        if self.cancel.load(Ordering::Relaxed) {
            self.runtime.lock().unwrap().stop()?;
            bail!("已取消连接");
        }
        probe?;
        self.message = "节点连接验证通过。".into();
        Ok(())
    }
    fn switch(&mut self, next: Preferences) -> Result<()> {
        let old = self.prefs.clone();
        let active = self.active();
        if active {
            self.runtime.lock().unwrap().stop()?;
        }
        self.prefs = next;
        let result = (|| {
            self.persist()?;
            if active {
                let i = self.selected().context("没有可用节点")?;
                self.connect_to(i)?;
            }
            Ok(())
        })();
        if let Err(e) = result {
            let _ = self.runtime.lock().unwrap().stop();
            self.prefs = old;
            let _ = self.persist();
            if active {
                if let Some(i) = self.selected() {
                    let _ = self.connect_to(i);
                }
            }
            return Err(e);
        }
        Ok(())
    }
    pub fn tick(&mut self) {
        if let Some(receiver) = &self.initial_update {
            match receiver.try_recv() {
                Ok(update) => {
                    self.initial_update = None;
                    if self.prefs.updates
                        && version(&text(&update, "version"))
                            > version(env!("CARGO_PKG_VERSION").split('-').next().unwrap())
                    {
                        self.message = format!(
                            "发现原生客户端 {}，可在设置中下载更新。",
                            text(&update, "version")
                        );
                        self.update = Some(update);
                        self.emit();
                    }
                }
                Err(mpsc::TryRecvError::Disconnected) => self.initial_update = None,
                Err(mpsc::TryRecvError::Empty) => {}
            }
        }
        if self.was_connected && !self.active() {
            let _ = self.runtime.lock().unwrap().stop();
            self.was_connected = false;
            self.message = "内核已退出，系统代理已释放。".into();
            self.emit();
        }
        if self.cache.as_ref().is_some_and(|c| !c.valid()) && !self.nodes.is_empty() {
            if self.active() {
                self.resume = self.selected().and_then(|i| self.nodes.get(i).cloned());
            }
            let _ = self.runtime.lock().unwrap().stop();
            self.nodes.clear();
            self.delays.clear();
            self.next_sync = Instant::now();
            self.message = "24 小时离线验证期限已到，等待服务恢复后重新验证。".into();
            self.emit();
        }
        if self.session.is_some() && Instant::now() >= self.next_sync {
            self.next_sync = Instant::now() + Duration::from_secs(300);
            if self.prefs.refresh || !self.fresh() {
                self.handle(Action {
                    name: "sync".into(),
                    ..Default::default()
                });
            }
        }
        let logs = self.logs.text();
        if logs != self.last_logs {
            self.last_logs = logs;
            self.emit();
        }
    }
    pub fn initialize(&mut self) {
        self.emit();
        if self.prefs.updates {
            let api = self.api.clone();
            let (tx, rx) = mpsc::channel();
            self.initial_update = Some(rx);
            std::thread::spawn(move || {
                if let Ok(update) = api.native_version() {
                    let _ = tx.send(update);
                }
            });
        }
        if self.session.is_some() {
            self.handle(Action {
                name: "sync".into(),
                ..Default::default()
            });
        }
    }
    pub fn handle(&mut self, a: Action) {
        self.cancel.store(false, Ordering::Relaxed);
        self.busy = true;
        self.message = "正在处理…".into();
        self.emit();
        match self.perform(&a) {
            Ok(()) => {}
            Err(error) => {
                if error
                    .downcast_ref::<ApiStatus>()
                    .is_some_and(|s| s.0 == 401)
                {
                    self.clear_session();
                    self.message = "登录已失效，请重新登录。".into()
                } else {
                    self.message = error.to_string();
                }
                self.logs.note("client", &redact(&self.message));
            }
        }
        self.busy = false;
        self.was_connected = self.active();
        self.emit();
    }
    fn perform(&mut self, a: &Action) -> Result<()> {
        match a.name.as_str() {
            "login" => {
                if self.active() {
                    bail!("请先断开代理再登录")
                };
                let paint = self.paint.clone();
                let mut v = self.view_minimal();
                let session = self.api.authorize(&self.cancel, move |message| {
                    v.message = message;
                    paint(v.clone());
                })?;
                self.clear_session();
                storage::save("session", &session)?;
                self.session = Some(session);
                self.sync()?;
            }
            "logout" => {
                let session = self.session.clone();
                self.clear_session();
                self.emit();
                if let Some(s) = &session {
                    let _ = self.api.post(s, "logout", json!({}));
                }
                self.message = "已退出登录，本地节点和会话已清除。".into();
            }
            "sync" | "account" => {
                self.next_sync = Instant::now() + Duration::from_secs(300);
                self.sync()?;
            }
            "connect" => {
                self.resume = None;
                if self.active() {
                    self.runtime.lock().unwrap().stop()?;
                    self.message = "已断开。".into()
                } else {
                    let i = self.selected().context("请先登录并获取节点")?;
                    self.connect_to(i)?;
                }
            }
            "node" => {
                let i = a.value.parse::<usize>()?;
                let node = self.nodes.get(i).context("节点不可用")?;
                let mut next = self.prefs.clone();
                next.selected = node.key();
                self.switch(next)?;
                self.message = if self.active() {
                    "节点已切换。"
                } else {
                    "节点选择已保存。"
                }
                .into();
            }
            "mode" => {
                let mut next = self.prefs.clone();
                next.mode = if a.value == "global" { 1 } else { 0 };
                self.switch(next)?;
                self.message = "代理模式已保存。".into();
            }
            "tun" => {
                let mut next = self.prefs.clone();
                next.tun = a.value == "true";
                if next.tun && !platform::is_admin() {
                    bail!("TUN 需要管理员权限，请从托盘退出后以管理员身份运行")
                };
                self.switch(next)?;
                self.message = "TUN 设置已保存。".into();
            }
            "system-proxy" => {
                let enabled = a.value == "true";
                if self.active() {
                    if enabled {
                        platform::enable_proxy(self.prefs.port)?
                    } else {
                        platform::restore_proxy(None)?
                    }
                }
                let old = self.prefs.system_proxy;
                self.prefs.system_proxy = enabled;
                if let Err(e) = self.persist() {
                    self.prefs.system_proxy = old;
                    if self.active() {
                        if old {
                            let _ = platform::enable_proxy(self.prefs.port);
                        } else {
                            let _ = platform::restore_proxy(None);
                        }
                    }
                    return Err(e);
                }
                self.message = "系统代理设置已保存。".into();
            }
            "probe-port" => {
                if self.active() {
                    bail!("请先断开后检测端口");
                }
                let port = a
                    .value
                    .parse::<u16>()
                    .context("请输入 1 到 65535 之间的端口")?;
                engine::check_port(port)?;
                self.message = format!("端口 {port} 可用");
            }
            "port" => {
                if self.active() {
                    bail!("请先断开后修改端口")
                };
                let port = a
                    .value
                    .parse::<u16>()
                    .context("请输入 1 到 65535 之间的端口")?;
                engine::check_port(port)?;
                self.prefs.port = port;
                self.persist()?;
                self.message = "混合端口已保存。".into();
            }
            "ipv6" | "startup" | "silent" | "updates" | "refresh" | "dark" => {
                if self.active() && a.name == "ipv6" {
                    bail!("请先断开代理")
                }
                let old = self.prefs.clone();
                let value = a.value == "true";
                match a.name.as_str() {
                    "ipv6" => self.prefs.ipv6 = value,
                    "startup" => self.prefs.startup = value,
                    "silent" => self.prefs.silent = value,
                    "updates" => self.prefs.updates = value,
                    "dark" => self.prefs.dark = value,
                    _ => self.prefs.refresh = value,
                };
                if a.name == "startup" || a.name == "silent" {
                    platform::startup(self.prefs.startup, self.prefs.silent)?;
                }
                if let Err(e) = self.persist() {
                    self.prefs = old;
                    return Err(e);
                }
                self.message = "设置已保存。".into();
            }
            "add-rule" | "remove-rule" | "preset" => {
                if self.active() {
                    bail!("请断开后修改规则")
                }
                if a.name == "add-rule" {
                    model::validate_rule(&a.value)?;
                    let prefix = a.value.rsplit_once(',').unwrap().0.to_owned();
                    self.prefs
                        .rules
                        .retain(|r| r.rsplit_once(',').unwrap().0 != prefix);
                    self.prefs.rules.insert(0, a.value.clone());
                } else if a.name == "remove-rule" {
                    let i = a.value.parse::<usize>()?;
                    if i < self.prefs.rules.len() {
                        self.prefs.rules.remove(i);
                    }
                } else {
                    let (key, policy) = a.value.split_once(',').context("策略无效")?;
                    if model::domains(key).is_none() {
                        bail!("未知内置规则")
                    };
                    if policy == "FOLLOW" {
                        self.prefs.perfect.remove(key);
                    } else {
                        self.prefs.perfect.insert(key.into(), policy.into());
                    }
                }
                self.persist()?;
                self.message = "规则已保存。".into();
            }
            "test" => {
                if !self.fresh() {
                    bail!("请先刷新订阅")
                };
                let indices: Vec<usize> = if a.value == "all" {
                    (0..self.nodes.len()).collect()
                } else {
                    vec![a.value.parse()?]
                };
                let mut snapshot = vec![];
                for i in &indices {
                    snapshot.push(self.nodes.get(*i).context("节点不可用")?.clone());
                    self.delays[*i] = None;
                }
                let cancel = self.cancel.clone();
                let logs = self.logs.clone();
                engine::delays(&snapshot, &cancel, logs, |i, ms, _| {
                    if !cancel.load(Ordering::Relaxed) {
                        self.delays[indices[i]] = Some(ms);
                        self.message = format!("正在测速 · {} / {}", i + 1, indices.len());
                        self.emit();
                    }
                })?;
                self.message = String::new();
            }
            "shop" => {
                let catalog = self.api.get(self.session()?, "catalog")?;
                let orders = self.api.get(self.session()?, "orders")?;
                self.products = crate::api::products(&catalog, &orders);
                self.orders.clear();
                self.checkout = None;
                self.order = None;
                self.qr.clear();
                self.message = String::new();
            }
            "orders" | "orders-next" | "orders-prev" => {
                let page = match a.name.as_str() {
                    "orders-next" => self.order_page + 1,
                    "orders-prev" => (self.order_page - 1).max(0),
                    _ => 0,
                };
                let response = self
                    .api
                    .get(self.session()?, &format!("orders?page={page}"))?;
                self.order_page = page;
                self.more_orders = flag(&response, "has_more");
                self.orders = response["orders"].as_array().cloned().unwrap_or_default();
                self.products.clear();
                self.checkout = None;
                self.order = None;
                self.message = if self.orders.is_empty() {
                    "暂无订单。".into()
                } else {
                    String::new()
                };
            }
            "checkout" => {
                let i = a.value.parse::<usize>()?;
                let p = self.products.get(i).context("套餐不存在")?;
                if !p.available {
                    bail!("此套餐暂不可购买")
                };
                self.checkout = Some(i);
                self.purchase_id = format!("{:032x}", rand::random::<u128>());
                self.order = None;
                self.message = String::new();
            }
            "purchase" => {
                let p = self
                    .products
                    .get(self.checkout.context("请先选择套餐")?)
                    .context("套餐不存在")?
                    .clone();
                if !p.available {
                    bail!("此套餐暂不可购买")
                }
                if p.pool == "residential" && p.kind != "traffic" && a.ack != model::ACK {
                    bail!("请完整输入家宽购买确认文字")
                }
                let mut data = json!({"request_id":self.purchase_id,"quoted_price":text(&p.value,"price"),"residential_ack":a.ack});
                if p.kind == "plan" {
                    let weekly = number(&p.value["days"]) > 0.0;
                    let qty = if weekly { 1 } else { a.qty };
                    if !(1..=24).contains(&qty) {
                        bail!("购买月数应为 1–24")
                    };
                    data["plan"] = p.value["id"].clone();
                    data["months"] = json!(qty);
                    data["coupon"] = json!(a.coupon.trim().to_uppercase());
                } else {
                    if !(1..=10000).contains(&a.qty) {
                        bail!("购买 GB 数无效")
                    };
                    data["pool"] = json!(p.pool);
                    data["gb"] = json!(a.qty);
                    if p.kind == "untimed" {
                        data["untimed"] = json!(true);
                        data["quoted_ips"] = p.value["ips"].clone();
                    }
                }
                let response = self.api.post(
                    self.session()?,
                    if p.kind == "plan" {
                        "purchase"
                    } else {
                        "traffic/purchase"
                    },
                    data,
                )?;
                let id = response["id"]
                    .as_str()
                    .context("订单已提交，请到订单列表核对，不要重复下单")?
                    .to_owned();
                self.load_order(&id)?;
                self.message = "订单已创建，请核对金额后付款。".into();
            }
            "detail" => {
                let id = if a.value == "current" {
                    self.order
                        .as_ref()
                        .and_then(|o| o["id"].as_str())
                        .context("订单不存在")?
                        .to_owned()
                } else {
                    let i = a.value.parse::<usize>()?;
                    self.orders
                        .get(i)
                        .and_then(|o| o["id"].as_str())
                        .context("订单不存在")?
                        .to_owned()
                };
                self.load_order(&id)?;
                self.message = String::new();
            }
            "copy-order" => {
                let id = self
                    .order
                    .as_ref()
                    .map(|o| text(o, "id"))
                    .context("订单不存在")?;
                arboard::Clipboard::new()?.set_text(id)?;
                self.message = "订单编号已复制。".into();
            }
            "qr" => {
                self.set_qr(a.value == "alipay")?;
                self.message = String::new();
            }
            "report" | "cancel-order" => {
                if !a.confirm {
                    bail!("请先勾选确认")
                }
                let order = self.order.as_ref().context("订单不存在")?.clone();
                let id = text(&order, "id");
                if a.name == "report" {
                    if !can_report(&order) {
                        bail!("此订单当前不能申报付款")
                    };
                    if chrono::NaiveDateTime::parse_from_str(&a.payment_time, "%Y-%m-%dT%H:%M")
                        .is_err()
                    {
                        bail!("付款时间格式应为 yyyy-MM-ddTHH:mm")
                    };
                    self.api.post(self.session()?,"orders/report",json!({"id":id,"amount":text(&order,"amount"),"payment_time":a.payment_time}))?;
                } else {
                    if !can_cancel(&order) {
                        bail!("此订单不能取消")
                    };
                    self.api
                        .post(self.session()?, "orders/cancel", json!({"id":id}))?;
                }
                self.load_order(&id)?;
                self.message = "操作已提交，订单状态已刷新。".into();
                self.next_sync = Instant::now();
            }
            "update" => {
                let update = self.api.native_version()?;
                let incoming = version(&text(&update, "version"));
                let current = version(env!("CARGO_PKG_VERSION").split('-').next().unwrap());
                if incoming > current {
                    self.message = format!(
                        "发现原生客户端 {}，点击确认下载并运行更新。",
                        text(&update, "version")
                    );
                    self.update = Some(update);
                } else {
                    self.update = None;
                    self.message = "当前已是最新原生客户端。".into();
                }
            }
            "install-update" => {
                let update = self.update.as_ref().context("请先检查更新")?;
                let path = self.api.download_update(self.session()?, update)?;
                self.runtime.lock().unwrap().stop()?;
                platform::launch_installer(&path)?;
                self.message = "安装程序已启动，请从托盘退出客户端后继续安装。".into();
            }
            _ => bail!("未知操作"),
        }
        Ok(())
    }
    fn view_minimal(&self) -> View {
        View {
            prefs: self.prefs.clone(),
            busy: true,
            message: self.message.clone(),
            signed_in: self.session.is_some(),
            ..Default::default()
        }
    }
    fn load_order(&mut self, id: &str) -> Result<()> {
        if id.is_empty() {
            bail!("订单编号无效")
        }
        let encoded = url::form_urlencoded::Serializer::new(String::new())
            .append_pair("id", id)
            .finish();
        let response = self
            .api
            .get(self.session()?, &format!("orders?{encoded}"))?;
        let rows = response["orders"].as_array().context("订单响应异常")?;
        if rows.len() != 1 || rows[0]["id"] != id {
            bail!("订单身份不匹配")
        }
        self.order = Some(rows[0].clone());
        self.checkout = None;
        self.set_qr(false)?;
        Ok(())
    }
    fn set_qr(&mut self, alipay: bool) -> Result<()> {
        use base64::Engine;
        self.qr.clear();
        if let Some(o) = &self.order {
            if can_report(o) {
                let code = text(o, if alipay { "alipay_qr" } else { "payment_qr" });
                if code.len() > 3 * 1024 * 1024 {
                    bail!("收款码过大")
                };
                self.qr = base64::engine::general_purpose::STANDARD
                    .decode(code)
                    .context("收款码无法读取，请刷新订单")?;
            }
        }
        Ok(())
    }
}
pub fn can_report(o: &Value) -> bool {
    o["status"] == "unpaid" || o["payment_state"] == "rejected"
}
pub fn can_cancel(o: &Value) -> bool {
    o["status"] == "unpaid"
}
pub fn status(o: &Value) -> &'static str {
    match o["payment_state"].as_str() {
        Some("rejected") => return "付款未到账 · 待补款",
        Some("overdue") => return "核实超时 · 账号暂停",
        Some("repayment_review") => return "补款待核实 · 账号暂停",
        _ => {}
    }
    match o["status"].as_str() {
        Some("complete") => {
            if o["payment_state"] == "pending" {
                "已开通 · 付款待核实"
            } else {
                "已开通"
            }
        }
        Some("unpaid") => "待付款",
        Some("cancelled") => "已取消",
        Some("scheduled") => "待生效",
        Some("retry") => "等待处理",
        Some("expired") => "已过期",
        _ => "处理中",
    }
}
fn version(s: &str) -> Vec<u32> {
    s.split('.').map(|v| v.parse().unwrap_or(0)).collect()
}
fn redact(s: &str) -> String {
    let r = regex::Regex::new(r"https?://\S+|[\w.+-]+@[\w.-]+\.[A-Za-z]+|\b[0-9a-fA-F]{32,}\b")
        .unwrap();
    r.replace_all(s, "[已隐藏]").chars().take(240).collect()
}
