#![cfg_attr(all(windows, not(debug_assertions)), windows_subsystem = "windows")]
mod api;
mod app;
mod engine;
mod model;
mod platform;
#[cfg(debug_assertions)]
mod preview;
mod storage;

use serde_json::Value;
use slint::{ComponentHandle, Model, ModelRc, VecModel};
use std::{
    sync::{
        atomic::{AtomicBool, Ordering},
        mpsc, Arc, Mutex,
    },
    time::Duration,
};
slint::include_modules!();

fn qr_image(bytes: &[u8]) -> slint::Image {
    if bytes.is_empty() {
        return slint::Image::default();
    }
    let mut limits = image::Limits::default();
    limits.max_image_width = Some(4096);
    limits.max_image_height = Some(4096);
    limits.max_alloc = Some(32 * 1024 * 1024);
    let mut reader = image::ImageReader::new(std::io::Cursor::new(bytes));
    let Ok(format) = image::guess_format(bytes) else {
        return slint::Image::default();
    };
    reader.set_format(format);
    reader.limits(limits);
    let Ok(image) = reader.decode() else {
        return slint::Image::default();
    };
    let image = image.to_rgba8();
    let buffer = slint::SharedPixelBuffer::<slint::Rgba8Pixel>::clone_from_slice(
        image.as_raw(),
        image.width(),
        image.height(),
    );
    slint::Image::from_rgba8(buffer)
}
fn reflow_catalog(ui: &AppWindow) {
    let columns = ui.get_catalog_columns().clamp(1, 3) as usize;
    let catalog = ui.get_catalog();
    let mut sections = Vec::new();
    for title in ["普通节点", "家宽 IP"] {
        let entries = catalog
            .iter()
            .filter(|item| item.section == title)
            .collect::<Vec<_>>();
        if entries.is_empty() {
            continue;
        }
        let rows = entries
            .chunks(columns)
            .map(|items| OfferRow {
                first: items[0].clone(),
                second: items.get(1).cloned().unwrap_or_default(),
                third: items.get(2).cloned().unwrap_or_default(),
                count: items.len() as i32,
            })
            .collect::<Vec<_>>();
        sections.push(OfferSection {
            title: title.into(),
            rows: ModelRc::new(VecModel::from(rows)),
        });
    }
    ui.set_sections(ModelRc::new(VecModel::from(sections)));
}

fn paint(ui: &AppWindow, v: app::View) {
    ui.set_busy(v.busy);
    ui.set_connected(v.connected);
    ui.set_signed_in(v.signed_in);
    ui.set_message_danger(
        [
            "失败",
            "错误",
            "不可用",
            "异常",
            "未能",
            "超时",
            "过期",
            "占用",
            "管理员权限",
            "失效",
            "无法",
            "缺少",
            "请先登录",
            "HTTP ",
        ]
        .iter()
        .any(|key| v.message.contains(key)),
    );
    ui.set_message(v.message.into());
    ui.set_account_text(v.email.into());
    ui.set_usage_text(v.usage.into());
    ui.set_ordinary_left(v.ordinary_left);
    ui.set_home_left(v.home_left);
    ui.set_expiry_text(v.expiry.clone().into());
    ui.set_ordinary_total(format!("{:.2}", v.ordinary_total / 1073741824.0).into());
    ui.set_ordinary_remaining(format!("{:.2}", v.ordinary_remaining / 1073741824.0).into());
    ui.set_home_total(format!("{:.2}", v.home_total / 1073741824.0).into());
    ui.set_home_remaining(format!("{:.2}", v.home_remaining / 1073741824.0).into());
    ui.set_has_ordinary(v.ordinary_total > 0.0);
    ui.set_has_home(v.home_total > 0.0);
    ui.set_tun(v.prefs.tun);
    ui.set_global_mode(v.prefs.mode == 1);
    ui.set_system_proxy(v.prefs.system_proxy);
    ui.set_ipv6(v.prefs.ipv6);
    ui.set_startup(v.prefs.startup);
    ui.set_silent(v.prefs.silent);
    ui.set_dark_mode(v.prefs.dark);
    ui.set_auto_update(v.prefs.updates);
    ui.set_auto_subscription(v.prefs.refresh);
    ui.set_port_text(v.prefs.port.to_string().into());
    ui.set_order_page(v.order_page);
    ui.set_more_orders(v.more_orders);
    ui.set_logs(v.logs.into());
    ui.set_rules(ModelRc::new(VecModel::from(
        v.prefs
            .rules
            .iter()
            .map(|r| r.clone().into())
            .collect::<Vec<slint::SharedString>>(),
    )));
    let nodes = v
        .nodes
        .iter()
        .enumerate()
        .map(|(i, n)| {
            let delay = v.delays.get(i).copied().flatten();
            NodeRow {
                title: format!(
                    "{} · {}",
                    match n.pool.as_str() {
                        "home" => "家宽 IP",
                        "untimed-home" => "不计时家宽",
                        "untimed-ordinary" => "不计时普通",
                        _ => "普通",
                    },
                    n.title()
                )
                .into(),
                detail: match model::text(&n.config, "type").as_str() {
                    "vless" => "VLESS TCP".into(),
                    "hysteria2" | "hy2" => "Hysteria 2".into(),
                    other => other.into(),
                },
                delay: delay
                    .map(|ms| {
                        if ms < 0 {
                            "timeout".into()
                        } else {
                            format!("{ms} ms").into()
                        }
                    })
                    .unwrap_or("未测速".into()),
                failed: delay.is_some_and(|ms| ms < 0),
                measured: delay.is_some(),
                selected: n.key() == v.prefs.selected,
            }
        })
        .collect::<Vec<_>>();
    if let Some(selected) = nodes.iter().find(|node| node.selected) {
        ui.set_selected_title(selected.title.clone());
        ui.set_selected_detail(selected.detail.clone());
        ui.set_selected_delay(selected.delay.clone());
        ui.set_selected_failed(selected.failed);
        ui.set_selected_measured(selected.measured);
    } else {
        ui.set_selected_title("选择节点".into());
        ui.set_selected_detail("暂无可用节点，请登录或刷新订阅".into());
        ui.set_selected_delay("".into());
        ui.set_selected_failed(false);
        ui.set_selected_measured(false);
    }
    ui.set_nodes(ModelRc::new(VecModel::from(nodes)));
    ui.set_presets(ModelRc::new(VecModel::from(
        [
            ("github", "GitHub"),
            ("google", "Google"),
            ("youtube", "YouTube"),
            ("ai", "AI"),
            ("netflix", "Netflix"),
            ("telegram", "Telegram"),
            ("ads", "广告"),
        ]
        .iter()
        .map(|(key, title)| PresetRow {
            key: (*key).into(),
            title: (*title).into(),
            policy: match v.prefs.perfect.get(*key).map(String::as_str) {
                Some("DIRECT") => 1,
                Some("PROXY") => 2,
                Some("REJECT") => 3,
                _ => 0,
            },
        })
        .collect::<Vec<_>>(),
    )));
    let offers = v
        .products
        .iter()
        .enumerate()
        .map(|(i, p)| {
            let value = &p.value;
            let unit = if p.kind == "plan" {
                if model::number(&value["days"]) > 0.0 {
                    format!("{} 天", model::text(value, "days"))
                } else {
                    "月".into()
                }
            } else {
                "GB".into()
            };
            let mut detail = if p.kind == "plan" {
                format!(
                    "{} GB 流量 · {} 个 IP",
                    model::text(value, "gb"),
                    model::text(value, "ips")
                )
            } else if p.kind == "untimed" {
                format!("独立计量，用完即停 · {} 个 IP", model::text(value, "ips"))
            } else {
                "本期有效，不改变到期时间".into()
            };
            if model::number(&value["gift_gb"]) > 0.0 {
                detail += &format!("\n赠 {} GB 家宽流量", model::text(value, "gift_gb"));
            }
            Offer {
                title: p
                    .title
                    .strip_prefix("普通 · ")
                    .or_else(|| p.title.strip_prefix("家宽 IP · "))
                    .unwrap_or(&p.title)
                    .into(),
                price: format!("¥{:.2}", model::number(&value["price"])).into(),
                unit: unit.into(),
                section: if p.pool == "residential" {
                    "家宽 IP".into()
                } else {
                    "普通节点".into()
                },
                detail: detail.into(),
                enabled: p.available,
                index: i as i32,
            }
        })
        .collect::<Vec<_>>();
    ui.set_catalog(ModelRc::new(VecModel::from(offers)));
    reflow_catalog(ui);
    ui.set_orders(ModelRc::new(VecModel::from(
        v.orders
            .iter()
            .enumerate()
            .map(|(i, o)| OrderRow {
                title: format!("{} · ¥{}", model::text(o, "id"), model::text(o, "amount")).into(),
                detail: app::status(o).into(),
                index: i as i32,
            })
            .collect::<Vec<_>>(),
    )));
    ui.set_checkout_visible(v.checkout.is_some());
    ui.set_checkout_title(v.checkout.unwrap_or_default().into());
    ui.set_order_visible(v.order.is_some());
    if let Some(order) = v.order {
        let id = model::text(&order, "id");
        if ui.get_current_order_id().as_str() != id {
            ui.set_current_order_id(id.into());
            ui.set_confirm_payment(false);
            ui.set_confirm_cancel(false);
            ui.set_payment_time(
                (chrono::Utc::now() + chrono::Duration::hours(8))
                    .format("%Y-%m-%dT%H:%M")
                    .to_string()
                    .into(),
            );
        }
        ui.set_order_title(
            format!(
                "订单 {}\n应付 ¥{}\n{}",
                model::text(&order, "id"),
                model::text(&order, "amount"),
                app::status(&order)
            )
            .into(),
        );
        ui.set_can_report(app::can_report(&order));
        ui.set_can_cancel(app::can_cancel(&order));
    } else {
        ui.set_current_order_id("".into());
        ui.set_order_title("".into());
        ui.set_can_report(false);
        ui.set_can_cancel(false);
    }
    ui.set_payment_image(qr_image(&v.qr));
}

#[cfg(windows)]
struct Tray {
    _icon: tray_icon::TrayIcon,
    connect: tray_icon::menu::MenuItem,
    tun: tray_icon::menu::CheckMenuItem,
    show_id: tray_icon::menu::MenuId,
    connect_id: tray_icon::menu::MenuId,
    tun_id: tray_icon::menu::MenuId,
    quit_id: tray_icon::menu::MenuId,
}
#[cfg(windows)]
impl Tray {
    fn new() -> anyhow::Result<Self> {
        use tray_icon::{
            menu::{CheckMenuItem, Menu, MenuItem, PredefinedMenuItem},
            Icon, TrayIconBuilder,
        };
        let menu = Menu::new();
        let show = MenuItem::new("打开 Rooney's Proxy", true, None);
        let connect = MenuItem::new("连接代理", true, None);
        let tun = CheckMenuItem::new("TUN 虚拟网卡", true, false, None);
        let quit = MenuItem::new("退出并断开", true, None);
        menu.append_items(&[
            &show,
            &PredefinedMenuItem::separator(),
            &connect,
            &tun,
            &PredefinedMenuItem::separator(),
            &quit,
        ])?;
        let image = image::load_from_memory(include_bytes!("../assets/Rooney.ico"))?.to_rgba8();
        let (w, h) = image.dimensions();
        let icon = Icon::from_rgba(image.into_raw(), w, h)?;
        let item = TrayIconBuilder::new()
            .with_menu(Box::new(menu))
            .with_icon(icon)
            .with_tooltip("Rooney's Proxy")
            .build()?;
        Ok(Self {
            _icon: item,
            show_id: show.id().clone(),
            connect_id: connect.id().clone(),
            tun_id: tun.id().clone(),
            quit_id: quit.id().clone(),
            connect,
            tun,
        })
    }
}
fn run() -> anyhow::Result<()> {
    let args: Vec<String> = std::env::args().skip(1).collect();
    if platform::guard_mode(&args) {
        return Ok(());
    }
    #[cfg(debug_assertions)]
    if args.first().is_some_and(|arg| arg == "--preview") {
        return preview::run(&args);
    }
    let _instance = platform::Instance::acquire()?;
    platform::restore_proxy(None)?;
    let prefs = storage::load::<model::Preferences>("preferences").unwrap_or_default();
    let ui = AppWindow::new()?;
    ui.set_app_version(env!("CARGO_PKG_VERSION").into());
    let reflow = ui.as_weak();
    ui.on_reflow(move || {
        if let Some(ui) = reflow.upgrade() {
            reflow_catalog(&ui);
        }
    });
    ui.set_dark_mode(prefs.dark);
    ui.set_edit_port(prefs.port.to_string().into());
    ui.set_payment_time(
        (chrono::Utc::now() + chrono::Duration::hours(8))
            .format("%Y-%m-%dT%H:%M")
            .to_string()
            .into(),
    );
    let cancel = Arc::new(AtomicBool::new(false));
    let logs = engine::Logs::default();
    let runtime = Arc::new(Mutex::new(engine::Runtime::new(logs.clone())));
    let weak = ui.as_weak();
    let render: app::Paint = Arc::new(move |state| {
        let _ = weak.upgrade_in_event_loop(move |ui| paint(&ui, state));
    });
    let (tx, rx) = mpsc::channel::<app::Action>();
    let app = app::App::new(runtime.clone(), cancel.clone(), logs, render)?;
    let worker = std::thread::spawn(move || {
        let mut app = app;
        app.initialize();
        loop {
            match rx.recv_timeout(Duration::from_millis(500)) {
                Ok(a) if a.name == "quit" => break,
                Ok(a) => app.handle(a),
                Err(mpsc::RecvTimeoutError::Timeout) => app.tick(),
                Err(_) => break,
            }
        }
    });
    let weak = ui.as_weak();
    let sender = tx.clone();
    let cancel_action = cancel.clone();
    ui.on_action(move |name, value| {
        let name = name.to_string();
        if name == "cancel" {
            cancel_action.store(true, Ordering::Relaxed);
            return;
        }
        if name == "quit" {
            cancel_action.store(true, Ordering::Relaxed);
            let _ = slint::quit_event_loop();
            return;
        }
        let Some(ui) = weak.upgrade() else { return };
        if ui.get_busy() {
            return;
        }
        let a = app::Action {
            name: name.clone(),
            value: value.to_string(),
            qty: ui.get_quantity(),
            coupon: ui.get_coupon().to_string(),
            ack: ui.get_acknowledgment().to_string(),
            payment_time: ui.get_payment_time().to_string(),
            confirm: if name == "cancel-order" {
                ui.get_confirm_cancel()
            } else {
                ui.get_confirm_payment()
            },
        };
        if name == "shop" {
            ui.set_shop_orders(false);
        }
        if matches!(name.as_str(), "orders" | "orders-next" | "orders-prev") {
            ui.set_shop_orders(true);
        }
        if name == "checkout" {
            ui.set_confirm_payment(false);
            ui.set_confirm_cancel(false);
            ui.set_coupon("".into());
            ui.set_acknowledgment("".into());
            ui.set_quantity(1);
        }
        ui.set_busy(true);
        let _ = sender.send(a);
    });
    #[cfg(windows)]
    let tray = Tray::new()?;
    #[cfg(windows)]
    let tray_timer = slint::Timer::default();
    #[cfg(windows)]
    {
        let weak = ui.as_weak();
        let tx = tx.clone();
        let cancel = cancel.clone();
        tray_timer.start(
            slint::TimerMode::Repeated,
            Duration::from_millis(200),
            move || {
                let Some(ui) = weak.upgrade() else { return };
                tray.connect.set_text(if ui.get_connected() {
                    "断开代理"
                } else {
                    "连接代理"
                });
                tray.connect.set_enabled(!ui.get_busy());
                tray.tun.set_checked(ui.get_tun());
                tray.tun.set_enabled(!ui.get_busy());
                while let Ok(e) = tray_icon::menu::MenuEvent::receiver().try_recv() {
                    if e.id == tray.show_id {
                        let _ = ui.show();
                    } else if e.id == tray.quit_id {
                        cancel.store(true, Ordering::Relaxed);
                        let _ = slint::quit_event_loop();
                    } else if !ui.get_busy() {
                        let action = if e.id == tray.connect_id {
                            Some(app::Action {
                                name: "connect".into(),
                                ..Default::default()
                            })
                        } else if e.id == tray.tun_id {
                            Some(app::Action {
                                name: "tun".into(),
                                value: (!ui.get_tun()).to_string(),
                                ..Default::default()
                            })
                        } else {
                            None
                        };
                        if let Some(a) = action {
                            ui.set_busy(true);
                            let _ = tx.send(a);
                        }
                    }
                }
                while let Ok(event) = tray_icon::TrayIconEvent::receiver().try_recv() {
                    if matches!(event, tray_icon::TrayIconEvent::DoubleClick { .. }) {
                        let _ = ui.show();
                    }
                }
            },
        );
        ui.window()
            .on_close_requested(|| slint::CloseRequestResponse::HideWindow);
    }
    #[cfg(not(windows))]
    ui.window().on_close_requested(|| {
        let _ = slint::quit_event_loop();
        slint::CloseRequestResponse::HideWindow
    });
    if !cfg!(windows) || !(prefs.silent || args.iter().any(|s| s == "--silent")) {
        ui.show()?;
    }
    slint::run_event_loop_until_quit()?;
    cancel.store(true, Ordering::Relaxed);
    let _ = runtime.lock().unwrap().stop();
    let _ = tx.send(app::Action {
        name: "quit".into(),
        ..Default::default()
    });
    // Network requests have bounded timeouts; no need to keep the process alive waiting for one.
    drop(worker);
    Ok(())
}

fn main() {
    if let Err(error) = run() {
        #[cfg(windows)]
        unsafe {
            let text: Vec<u16> = error.to_string().encode_utf16().chain(Some(0)).collect();
            let title: Vec<u16> = "Rooney's Proxy".encode_utf16().chain(Some(0)).collect();
            windows_sys::Win32::UI::WindowsAndMessaging::MessageBoxW(
                std::ptr::null_mut(),
                text.as_ptr(),
                title.as_ptr(),
                0x10,
            );
        }
        #[cfg(not(windows))]
        eprintln!("{error}");
    }
}
