use anyhow::{bail, Result};
use serde::{Deserialize, Serialize};
use serde_json::{json, Value};
use sha2::{Digest, Sha256};
use std::collections::BTreeMap;

pub const SITES: [&str; 2] = [
    "https://best.rooney1225.win",
    "https://store.rooney1225.win",
];
pub const ACK: &str = "我已了解情况，代理只提供稳定干净的IP";
pub const CORE_VERSION: &str = "1.19.36";
pub const CORE_ZIP_SHA: &str = "db4f54de11ebc2e8dcfeb1fe5bee722a4cdcafe66c5f79fc652a55ad98911609";
pub const CORE_EXE_SHA: &str = "b52a72e207ada0074425e75e7bdf8c0cfdf30d5db507a6d9bc52acd7efa1a74b";
pub fn now() -> u64 {
    std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .unwrap_or_default()
        .as_secs()
}
pub fn hash(bytes: &[u8]) -> String {
    format!("{:x}", Sha256::digest(bytes))
}
pub fn text(v: &Value, key: &str) -> String {
    match &v[key] {
        Value::String(s) => s.clone(),
        Value::Null => String::new(),
        x => x.to_string(),
    }
}
pub fn number(v: &Value) -> f64 {
    v.as_f64()
        .or_else(|| v.as_str()?.parse().ok())
        .unwrap_or(0.0)
}
pub fn flag(v: &Value, key: &str) -> bool {
    v[key].as_bool().unwrap_or(false)
}

#[derive(Clone, Serialize, Deserialize)]
#[serde(default)]
pub struct Preferences {
    pub port: u16,
    pub mode: u8,
    pub selected: String,
    pub system_proxy: bool,
    pub tun: bool,
    pub ipv6: bool,
    pub startup: bool,
    pub silent: bool,
    pub dark: bool,
    pub updates: bool,
    pub refresh: bool,
    pub rules: Vec<String>,
    pub perfect: BTreeMap<String, String>,
}
impl Default for Preferences {
    fn default() -> Self {
        Self {
            port: 7897,
            mode: 0,
            selected: String::new(),
            system_proxy: true,
            tun: false,
            ipv6: false,
            startup: false,
            silent: false,
            dark: false,
            updates: true,
            refresh: true,
            rules: vec![],
            perfect: BTreeMap::new(),
        }
    }
}
impl Preferences {
    pub fn validate(&self) -> Result<()> {
        if self.port == 0 || self.mode > 1 || self.rules.len() > 200 || self.perfect.len() > 7 {
            bail!("设置无效")
        }
        for rule in &self.rules {
            validate_rule(rule)?;
        }
        for (key, policy) in &self.perfect {
            if domains(key).is_none() || !["DIRECT", "PROXY", "REJECT"].contains(&policy.as_str()) {
                bail!("内置规则无效")
            }
        }
        Ok(())
    }
}
pub fn validate_rule(s: &str) -> Result<()> {
    let re = regex::Regex::new(
        r"\A(DOMAIN|DOMAIN-SUFFIX|DOMAIN-KEYWORD),[a-zA-Z0-9_-][a-zA-Z0-9._-]{0,252},(DIRECT|PROXY|REJECT)\z",
    )?;
    if !re.is_match(s) || s.contains("..") {
        bail!("请输入合法的域名规则")
    }
    Ok(())
}
pub fn domains(key: &str) -> Option<&'static str> {
    Some(match key {
    "github"=>"github.com github.io githubusercontent.com githubassets.com github.dev",
    "google"=>"google.com googleapis.com gstatic.com googleusercontent.com gmail.com google.co.jp google.com.hk",
    "youtube"=>"youtube.com youtu.be googlevideo.com ytimg.com youtube-nocookie.com",
    "ai"=>"openai.com chatgpt.com oaistatic.com oaiusercontent.com anthropic.com claude.ai gemini.google.com perplexity.ai",
    "netflix"=>"netflix.com nflxvideo.net nflximg.net nflxso.net nflxext.com",
    "telegram"=>"telegram.org t.me telegram.me telegra.ph telegram-cdn.org",
    "ads"=>"doubleclick.net googlesyndication.com googleadservices.com adservice.google.com adsrvr.org",_=>return None })
}

#[derive(Clone, Serialize, Deserialize)]
pub struct Node {
    pub pool: String,
    pub config: Value,
}
impl Node {
    pub fn title(&self) -> String {
        text(&self.config, "name")
            .replace("DMIT", "USA2")
            .replace("dmit", "USA2")
    }
    pub fn key(&self) -> String {
        let mut value = self.config.clone();
        value.as_object_mut().unwrap().remove("name");
        hash(
            serde_json::to_string(&json!([self.pool, value]))
                .unwrap()
                .as_bytes(),
        )
    }
    pub fn same_endpoint(&self, other: &Self) -> bool {
        self.pool == other.pool
            && ["type", "server", "port", "uuid", "password"]
                .iter()
                .all(|k| self.config[k] == other.config[k])
    }
}
#[derive(Clone, Serialize, Deserialize)]
pub struct Cached {
    pub verified_at: u64,
    pub email: String,
    pub origin: String,
    pub nodes: Vec<Node>,
    pub member: Value,
    pub usage: Value,
}
impl Cached {
    pub fn valid(&self) -> bool {
        self.verified_at <= now() && now() - self.verified_at < 86400
    }
}

// Deserialize protocol scalar strings directly from YAML, before conversion to JSON.
// This preserves credentials such as an unquoted Reality short-id `00000123`.
#[derive(Deserialize, Serialize)]
#[serde(rename_all = "kebab-case")]
struct ScalarNode {
    name: Option<String>,
    server: Option<String>,
    uuid: Option<String>,
    password: Option<String>,
    flow: Option<String>,
    encryption: Option<String>,
    network: Option<String>,
    servername: Option<String>,
    sni: Option<String>,
    client_fingerprint: Option<String>,
    obfs: Option<String>,
    obfs_password: Option<String>,
    fingerprint: Option<String>,
    packet_encoding: Option<String>,
    ports: Option<String>,
    reality_opts: Option<ScalarReality>,
}
#[derive(Deserialize, Serialize)]
#[serde(rename_all = "kebab-case")]
struct ScalarReality {
    public_key: Option<String>,
    short_id: Option<String>,
}
#[derive(Deserialize)]
struct ScalarSubscription {
    proxies: Vec<ScalarNode>,
}

pub fn parse_nodes(raw: &str, explicit_pool: Option<&str>) -> Result<Vec<Node>> {
    if raw.len() > 2 * 1024 * 1024 {
        bail!("订阅过大")
    }
    let scalars: ScalarSubscription = serde_yaml::from_str(raw)?;
    let doc: Value = serde_yaml::from_str(raw)?;
    let rows = doc["proxies"]
        .as_array()
        .ok_or_else(|| anyhow::anyhow!("订阅缺少节点列表"))?;
    let mut result = Vec::new();
    for (index, raw) in rows.iter().enumerate() {
        let mut p = raw.clone();
        let scalar = serde_json::to_value(&scalars.proxies[index])?;
        if let Some(target) = p.as_object_mut() {
            for (key, value) in scalar.as_object().unwrap() {
                if key == "reality-opts" {
                    if let Some(original) = target.get_mut(key).and_then(Value::as_object_mut) {
                        for (k, v) in value.as_object().into_iter().flatten() {
                            if !v.is_null() {
                                original.insert(k.clone(), v.clone());
                            }
                        }
                    }
                } else if !value.is_null() {
                    target.insert(key.clone(), value.clone());
                }
            }
        }
        let kind = text(&p, "type");
        if kind != "vless" && kind != "hysteria2" && kind != "hy2" {
            continue;
        }
        let Some(obj) = p.as_object_mut() else {
            continue;
        };
        obj.insert(
            "type".into(),
            json!(if kind == "hy2" {
                "hysteria2"
            } else {
                kind.as_str()
            }),
        );
        let mut out = serde_json::Map::new();
        for key in "name type server port uuid password flow encryption network servername sni client-fingerprint obfs obfs-password up down ports fingerprint packet-encoding hop-interval name-cert-verify skip-cert-verify alpn reality-opts udp tls".split(' ') {
            if let Some(v)=obj.get(key) { out.insert(key.into(),v.clone()); }
        }
        let mut p = Value::Object(out);
        if p["server"].as_str().is_none()
            || !p["port"].as_u64().is_some_and(|n| n > 0 && n <= 65535)
        {
            continue;
        }
        p["udp"] = json!(true);
        if kind == "vless" {
            if p["uuid"].as_str().is_none() {
                continue;
            }
            let net = text(&p, "network");
            if !["", "tcp", "raw"].contains(&net.as_str()) {
                continue;
            }
            p["network"] = json!("tcp");
            if p["servername"].is_null() && !p["sni"].is_null() {
                p["servername"] = p["sni"].clone()
            }
            if !p["reality-opts"].is_null() {
                if text(&p["reality-opts"], "public-key").is_empty() {
                    bail!("Reality 公钥缺失")
                }
                p["tls"] = json!(true);
                if p["client-fingerprint"].is_null() {
                    p["client-fingerprint"] = doc
                        .get("global-client-fingerprint")
                        .cloned()
                        .unwrap_or(json!("chrome"));
                }
            }
        } else {
            if p["password"].as_str().is_none() {
                continue;
            }
            if p["sni"].is_null() && !p["servername"].is_null() {
                p["sni"] = p["servername"].clone()
            }
        }
        let name = text(&p, "name");
        let pool = explicit_pool.map(str::to_owned).unwrap_or_else(|| {
            if name.starts_with("家宽 IP · ") || name.contains("家宽节点+") {
                "home".into()
            } else {
                "ordinary".into()
            }
        });
        p["name"] = json!(name.replace("DMIT", "USA2").replace("dmit", "USA2"));
        let node = Node { pool, config: p };
        if !result.iter().any(|n: &Node| n.key() == node.key()) {
            result.push(node)
        }
        if result.len() > 256 {
            bail!("订阅节点数量过多")
        }
    }
    if result.is_empty() && !rows.is_empty() {
        bail!("没有支持的节点，当前支持 Reality TCP 和 Hysteria 2")
    }
    Ok(result)
}
pub fn configuration(p: &Preferences, node: &Node) -> Result<Value> {
    p.validate()?;
    let mut proxy = node.config.clone();
    proxy["name"] = json!("PROXY");
    let mut rules = Vec::new();
    if p.mode == 0 {
        rules.extend(p.rules.clone());
        rules.extend(
            [
                "IP-CIDR,127.0.0.0/8,DIRECT,no-resolve",
                "IP-CIDR,10.0.0.0/8,DIRECT,no-resolve",
                "IP-CIDR,192.168.0.0/16,DIRECT,no-resolve",
                "IP-CIDR,172.16.0.0/12,DIRECT,no-resolve",
            ]
            .map(str::to_owned),
        );
        if p.ipv6 {
            rules.extend(
                [
                    "IP-CIDR6,::1/128,DIRECT,no-resolve",
                    "IP-CIDR6,fc00::/7,DIRECT,no-resolve",
                    "IP-CIDR6,fe80::/10,DIRECT,no-resolve",
                ]
                .map(str::to_owned),
            )
        }
        for (key, policy) in &p.perfect {
            for domain in domains(key).unwrap().split(' ') {
                rules.push(format!("DOMAIN-SUFFIX,{domain},{policy}"));
            }
        }
        rules.push("DOMAIN-SUFFIX,cn,DIRECT".into());
    }
    rules.push("MATCH,PROXY".into());
    Ok(
        json!({"mixed-port":p.port,"bind-address":"127.0.0.1","allow-lan":false,"mode":"rule","ipv6":p.ipv6,"proxies":[proxy],"rules":rules,"rule-providers":{},"dns":{"enable":p.tun,"ipv6":p.ipv6,"enhanced-mode":"fake-ip","proxy-server-nameserver":["https://dns.alidns.com/dns-query","https://doh.pub/dns-query"],"nameserver":["https://dns.alidns.com/dns-query","https://doh.pub/dns-query"]},"tun":{"enable":p.tun,"inet6-address":if p.ipv6{vec!["fdfe:dcba:9876::1/126"]}else{vec![]},"device":"RooneyProxy","stack":"mixed","auto-route":true,"strict-route":true,"auto-detect-interface":true,"dns-hijack":["any:53"]}}),
    )
}
pub fn replacement(nodes: &[Node], old: &Node) -> Option<usize> {
    nodes.iter().position(|n| n.same_endpoint(old)).or_else(|| {
        nodes
            .iter()
            .position(|n| n.pool == old.pool && n.config["type"] == old.config["type"])
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn rules_and_global_never_fall_to_direct() {
        let n = Node {
            pool: "ordinary".into(),
            config: json!({"type":"vless","server":"example.invalid","port":443,"uuid":"fixture"}),
        };
        for mode in [0, 1] {
            let p = Preferences {
                mode,
                ..Default::default()
            };
            let c = configuration(&p, &n).unwrap();
            assert_eq!(c["mode"], "rule");
            assert_eq!(
                c["rules"].as_array().unwrap().last().unwrap(),
                "MATCH,PROXY"
            );
        }
    }
    #[test]
    fn pool_separation() {
        let n = Node {
            pool: "monthly".into(),
            config: json!({"type":"vless"}),
        };
        let mut other = n.clone();
        other.pool = "untimed".into();
        assert_eq!(replacement(&[other], &n), None);
    }
    #[test]
    fn preserve_reality_and_hy2() {
        let raw = r#"global-client-fingerprint: firefox
proxies:
- {name: r, type: vless, server: example.invalid, port: 443, uuid: fixture, encryption: custom, network: raw, reality-opts: {public-key: fixture, short-id: abcd, support-x25519mlkem768: true}}
- {name: h, type: hysteria2, server: example.invalid, port: 443, password: fixture, obfs: salamander, obfs-password: fixture, skip-cert-verify: false, alpn: [h3]}
"#;
        let n = parse_nodes(raw, None).unwrap();
        assert_eq!(n[0].config["client-fingerprint"], "firefox");
        assert_eq!(n[0].config["encryption"], "custom");
        assert_eq!(n[0].config["reality-opts"]["support-x25519mlkem768"], true);
        assert_eq!(n[1].config["obfs-password"], "fixture");
        assert_eq!(n[1].config["skip-cert-verify"], false);
    }
    #[test]
    fn replacement_keeps_protocol_and_pool() {
        let old = Node {
            pool: "home".into(),
            config: json!({"type":"vless","server":"old.invalid","port":443,"uuid":"old"}),
        };
        let wrong_pool = Node {
            pool: "ordinary".into(),
            config: old.config.clone(),
        };
        let wrong_type = Node {
            pool: "home".into(),
            config: json!({"type":"hysteria2","server":"other.invalid","port":443,"password":"fixture"}),
        };
        let correct = Node {
            pool: "home".into(),
            config: json!({"type":"vless","server":"new.invalid","port":443,"uuid":"new"}),
        };
        assert_eq!(
            replacement(&[wrong_pool.clone(), wrong_type.clone()], &old),
            None
        );
        assert_eq!(
            replacement(&[wrong_pool, wrong_type, correct], &old),
            Some(2)
        );
    }
    #[test]
    fn empty_subscription_is_distinct_from_unsupported() {
        assert!(parse_nodes("proxies: []", None).unwrap().is_empty());
        assert!(parse_nodes("proxies: [{name: unsupported, type: unknown}]", None).is_err());
    }
    #[test]
    fn cache_expires_and_rejects_future_timestamps() {
        let mut cache = Cached {
            verified_at: now(),
            email: String::new(),
            origin: SITES[0].into(),
            nodes: vec![],
            member: Value::Null,
            usage: Value::Null,
        };
        assert!(cache.valid());
        cache.verified_at = now() - 86400;
        assert!(!cache.valid());
        cache.verified_at = now() + 600;
        assert!(!cache.valid());
    }
    #[test]
    fn numeric_credentials_keep_yaml_scalar_text() {
        let n = parse_nodes("proxies:\n- {name: r, type: vless, server: example.invalid, port: 443, uuid: fixture, reality-opts: {public-key: fixture, short-id: 00000123}}\n- {name: h, type: hysteria2, server: example.invalid, port: 443, password: 0012345, obfs: salamander, obfs-password: 0005678}\n", None).unwrap();
        assert_eq!(n[0].config["reality-opts"]["short-id"], "00000123");
        assert_eq!(n[1].config["password"], "0012345");
        assert_eq!(n[1].config["obfs-password"], "0005678");
    }
    #[test]
    fn core_accepts_generated_configs_when_available() {
        let Some(exe) = std::env::var_os("MIHOMO") else {
            return;
        };
        let nodes = parse_nodes("proxies:\n- {name: r, type: vless, server: example.invalid, port: 443, uuid: 11111111-1111-4111-8111-111111111111, tls: true, servername: example.invalid, reality-opts: {public-key: AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA, short-id: 00000123}}\n- {name: h, type: hysteria2, server: example.invalid, port: 443, password: fixture, obfs: salamander, obfs-password: fixture, sni: example.invalid, alpn: [h3], skip-cert-verify: false}\n", None).unwrap();
        let dir = std::env::temp_dir().join(format!(
            "rooney-native-config-test-{:016x}",
            rand::random::<u64>()
        ));
        std::fs::create_dir(&dir).unwrap();
        let result = (|| -> Result<()> {
            for node in nodes {
                for mode in [0, 1] {
                    for tun in [false, true] {
                        for ipv6 in [false, true] {
                            let prefs = Preferences {
                                mode,
                                tun,
                                ipv6,
                                ..Default::default()
                            };
                            let file = dir.join("fixture.json");
                            std::fs::write(
                                &file,
                                serde_json::to_vec(&configuration(&prefs, &node)?)?,
                            )?;
                            let output = crate::platform::command(&exe)
                                .arg("-t")
                                .arg("-d")
                                .arg(&dir)
                                .arg("-f")
                                .arg(&file)
                                .output()?;
                            if !output.status.success() {
                                bail!(
                                    "fixture config rejected: {} {}",
                                    String::from_utf8_lossy(&output.stdout),
                                    String::from_utf8_lossy(&output.stderr)
                                );
                            }
                        }
                    }
                }
            }
            Ok(())
        })();
        let _ = std::fs::remove_dir_all(dir);
        result.unwrap();
    }
    #[test]
    fn rejects_rule_injection() {
        assert!(validate_rule("DOMAIN-SUFFIX,example.com,PROXY\nMATCH,DIRECT").is_err());
    }
}
