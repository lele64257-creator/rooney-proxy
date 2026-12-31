//! Debug-only local rendering fixtures. No account, network, proxy, or storage operations.
use super::*;
use crate::api::Product;
use slint::platform::{
    software_renderer::{MinimalSoftwareWindow, RepaintBufferType},
    Platform, WindowAdapter,
};
use std::rc::Rc;
struct PreviewPlatform(Rc<MinimalSoftwareWindow>);
impl Platform for PreviewPlatform {
    fn create_window_adapter(&self) -> Result<Rc<dyn WindowAdapter>, slint::PlatformError> {
        Ok(self.0.clone())
    }
}

pub fn run(args: &[String]) -> anyhow::Result<()> {
    let output =
        std::path::PathBuf::from(args.get(1).context("preview output directory required")?);
    std::fs::create_dir_all(&output)?;
    let width = args
        .get(2)
        .and_then(|s| s.parse::<u32>().ok())
        .unwrap_or(1100);
    let height = args
        .get(3)
        .and_then(|s| s.parse::<u32>().ok())
        .unwrap_or(780);
    let window = MinimalSoftwareWindow::new(RepaintBufferType::NewBuffer);
    slint::platform::set_platform(Box::new(PreviewPlatform(window.clone())))?;
    let ui = AppWindow::new()?;
    ui.set_app_version(env!("CARGO_PKG_VERSION").into());
    ui.window()
        .set_size(slint::LogicalSize::new(width as f32, height as f32));
    let weak = ui.as_weak();
    ui.on_reflow(move || {
        if let Some(ui) = weak.upgrade() {
            reflow_catalog(&ui);
        }
    });
    let mut view = app::View {
        signed_in: true, email: "preview@example.invalid".into(), expiry: "2027-01-28 18:00（香港时间）".into(),
        ordinary_left: 0.66375, home_left: 0.8, ordinary_total: 40.0*1073741824.0,
        ordinary_remaining:26.55*1073741824.0,home_total:10.0*1073741824.0,home_remaining:8.0*1073741824.0,
        usage:"普通：已用 13.45 GB / 总量 40.00 GB\n家宽：已用 2.00 GB / 剩余 8.00 GB".into(),
        logs:"12:30:05 configuration 节点配置检查通过\n12:30:06 connection 内核监听就绪，代理已启动\n12:30:07 probe 节点连接验证通过\n12:31:02 test 节点 1 128 ms".into(),
        ..Default::default()
    };
    for (pool, name, kind) in [
        ("ordinary", "USA1-Reality", "vless"),
        ("ordinary", "USA1-hysteria", "hysteria2"),
        ("ordinary", "USA2-Reality", "vless"),
        ("ordinary", "USA2-hysteria", "hysteria2"),
        ("home", "美国家宽 · PureIP", "vless"),
    ] {
        view.nodes.push(model::Node{pool:pool.into(),config:serde_json::json!({"name":name,"type":kind,"server":format!("{}.{}.fixture.invalid",pool,name.to_lowercase()),"port":443,"uuid":"11111111-1111-4111-8111-111111111111","password":"fixture"})});
    }
    view.prefs.selected = view.nodes[0].key();
    view.delays = vec![Some(128), Some(137), Some(152), Some(-1), None];
    for (pool, name, gb, ips, price, gift) in [
        ("ordinary", "轻量套餐", 15, 1, 9.9, 0),
        ("ordinary", "流媒体 + 轻度 AI", 40, 1, 19.9, 0),
        ("ordinary", "大流量套餐", 60, 2, 35.9, 10),
        ("residential", "家宽 IP · 10 GB", 10, 1, 15.0, 0),
        ("residential", "家宽 IP · 30 GB", 30, 1, 28.8, 0),
        ("residential", "家宽 IP · 50 GB", 50, 1, 66.6, 0),
    ] {
        view.products.push(Product {
            title: name.into(),
            pool: pool.into(),
            kind: "plan".into(),
            value: serde_json::json!({"price":price,"gb":gb,"ips":ips,"gift_gb":gift}),
            available: true,
        });
    }
    view.products.insert(
        3,
        Product {
            title: "普通 · 当期流量加购".into(),
            pool: "ordinary".into(),
            kind: "traffic".into(),
            value: serde_json::json!({"price":0.9}),
            available: true,
        },
    );
    view.prefs.rules = vec![
        "DOMAIN-SUFFIX,example.com,PROXY".into(),
        "DOMAIN-SUFFIX,example.cn,DIRECT".into(),
    ];
    view.prefs.perfect.insert("github".into(), "PROXY".into());
    let cases: Vec<_> = (0..14)
        .map(|i| (i % 7, i >= 7, "normal"))
        .chain([
            (2, false, "checkout"),
            (2, false, "order"),
            (5, false, "port"),
            (0, false, "login"),
            (1, false, "error"),
            (2, false, "orders"),
            (0, false, "connected"),
        ])
        .collect();
    ui.show()?;
    for (i, &(page, dark, kind)) in cases.iter().enumerate() {
        let mut state = view.clone();
        state.prefs.dark = dark;
        if kind == "connected" {
            state.connected = true;
            state.prefs.tun = true;
            state.prefs.mode = 1;
        }
        if kind == "login" {
            state.signed_in = false;
            state.nodes.clear();
            state.delays.clear();
        }
        if kind == "error" {
            state.message = "订阅暂时无法刷新，请检查网络。".into();
        }
        if kind == "checkout" {
            state.checkout = Some("流媒体 + 轻度 AI · ¥19.90（单价，最终金额以订单为准）".into());
        }
        if kind == "order" {
            state.order =
                Some(serde_json::json!({"id":"PREVIEW-ONLY","amount":"19.90","status":"unpaid"}));
        }
        if kind == "orders" {
            state.products.clear();
            state.orders = vec![
                serde_json::json!({"id":"PREVIEW-ONLY","amount":"19.90","status":"complete","payment_state":"pending"}),
            ];
        }
        paint(&ui, state);
        ui.set_page(page);
        ui.set_shop_orders(kind == "orders");
        ui.set_port_dialog(kind == "port");
        slint::platform::update_timers_and_animations();
        ui.window().request_redraw();
        let mut buffer = slint::SharedPixelBuffer::<slint::Rgb8Pixel>::new(width, height);
        window.draw_if_needed(|renderer| {
            renderer.render(buffer.make_mut_slice(), width as usize);
        });
        // Resolve layout invalidations triggered by the first frame before capture.
        slint::platform::update_timers_and_animations();
        ui.window().request_redraw();
        window.draw_if_needed(|renderer| {
            renderer.render(buffer.make_mut_slice(), width as usize);
        });
        let file = output.join(format!(
            "{i:02}-page-{page}-{}-{kind}.png",
            if dark { "dark" } else { "light" }
        ));
        let ink = if dark { 246i32 } else { 22i32 };
        let foreground = buffer
            .as_slice()
            .iter()
            .enumerate()
            .filter(|(index, pixel)| {
                let x = (*index as u32) % width;
                let y = (*index as u32) / width;
                x > if width <= 900 { 185 } else { 215 }
                    && y > 160
                    && y < height - 45
                    && (i32::from(pixel.r) - ink).abs() < 35
                    && (i32::from(pixel.g) - ink).abs() < 35
                    && (i32::from(pixel.b) - ink).abs() < 35
            })
            .count();
        anyhow::ensure!(
            foreground > 75,
            "Preview page {page} {kind} has collapsed or empty content ({foreground} pixels)"
        );
        image::save_buffer(
            &file,
            buffer.as_bytes(),
            width,
            height,
            image::ColorType::Rgb8,
        )?;
        println!("Rendered {}", file.display());
    }
    Ok(())
}
use anyhow::Context;
