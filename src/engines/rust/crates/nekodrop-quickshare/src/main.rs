// SPDX-License-Identifier: GPL-2.0-only
//! The worker `nekodrop-core` starts: commands on stdin, events on stdout, log
//! lines on stderr.
use nekodrop_plugin_sdk::PluginLaunchOptions;
use nekodrop_quickshare::{
    lan::{parse_nets, Lan},
    mdns, selftest,
    transfer::Payload,
    Config, Engine, PORT,
};
use serde_json::{json, Value};
use std::{
    io::{self, BufRead, Write},
    net::SocketAddrV4,
    path::PathBuf,
    sync::Arc,
};
use tokio::{net::TcpListener, sync::mpsc};

#[tokio::main]
async fn main() -> Result<(), Box<dyn std::error::Error>> {
    let args: Vec<String> = std::env::args().skip(1).collect();
    if args.iter().any(|a| a == "--selftest") {
        selftest::run().await?;
        println!(r#"{{"quickshare_selftest":"passed"}}"#);
        return Ok(());
    }
    let options = PluginLaunchOptions::parse(&args);
    let extra = |name: &str| {
        let at = options.extra_args.iter().position(|a| a == name)?;
        options.extra_args.get(at + 1).cloned()
    };
    let port = extra("--port").map_or(Ok(PORT), |p| p.parse())?;
    let name = match options.device_name.trim() {
        "" => gethostname::gethostname().to_string_lossy().into_owned(),
        name => name.to_owned(),
    };
    let folder = PathBuf::from(&options.save_folder);
    std::fs::create_dir_all(&folder)?;

    let nets = parse_nets(&options.address, options.prefix.clamp(1, 32));
    let config = Config {
        name,
        folder,
        endpoint_id: extra("--endpoint-id").unwrap_or_else(mdns::stable_endpoint_id),
    };
    let (engine, mut events) = Engine::new(config, Lan::new(nets));
    std::thread::spawn(move || {
        let mut out = io::stdout().lock();
        while let Some(event) = events.blocking_recv() {
            if writeln!(out, "{event}").and_then(|()| out.flush()).is_err() {
                break;
            }
        }
    });

    let bluetooth = TcpListener::bind(("127.0.0.1", 0)).await?;
    let bluetooth_port = bluetooth.local_addr()?.port();
    tokio::spawn(engine.clone().serve_bluetooth(bluetooth));
    let mut bound = Vec::new();
    for net in engine.lan().nets() {
        let listener = match TcpListener::bind((net.address, port)).await {
            Ok(l) => Some(l),
            Err(e) => {
                eprintln!("Quick Share cannot listen on {}:{port}: {e}; trying ephemeral port", net.address);
                TcpListener::bind((net.address, 0)).await.ok()
            }
        };
        if let Some(listener) = listener {
            let actual_port = listener.local_addr().map(|a| a.port()).unwrap_or(port);
            bound.push(SocketAddrV4::new(net.address, actual_port));
            tokio::spawn(engine.clone().serve_lan(listener));
        }
    }
    eprintln!("Quick Share listening (LAN={bound:?}, Bluetooth relay={bluetooth_port})");
    let advertised = engine.lan().advertised().into_iter().map(|n| n.address);
    let advertised = advertised
        .filter(|a| bound.iter().any(|b| b.ip() == a))
        .collect();
    let announce_port = bound.first().map(|b| b.port()).unwrap_or(port);
    engine.lan().set_bound(bound.clone());
    let announcer = tokio::spawn(engine.clone().announce(announce_port, advertised));
    tokio::spawn(engine.clone().discover());
    let listening_addrs: Vec<String> = bound.iter().map(|b| b.to_string()).collect();
    engine.emit("ready", json!({"port": announce_port, "addresses": listening_addrs}));

    let (tx, mut commands) = mpsc::unbounded_channel();
    std::thread::spawn(move || {
        for line in io::stdin().lock().lines().map_while(Result::ok) {
            if tx.send(line).is_err() {
                break;
            }
        }
    });
    while let Some(line) = commands.recv().await {
        let Ok(command) = serde_json::from_str::<Value>(&line) else {
            continue;
        };
        if command["do"] == "quit" {
            break;
        }
        handle(&engine, &command, bluetooth_port);
    }
    // Dropping the announcer withdraws the mDNS records.
    announcer.abort();
    let _ = announcer.await;
    Ok(())
}

fn handle(engine: &Arc<Engine>, command: &Value, bluetooth_port: u16) {
    let text = |key: &str| command[key].as_str().unwrap_or_default();
    let list = |key: &str| -> Vec<String> {
        let items = command[key].as_array().into_iter().flatten();
        items
            .filter_map(|v| v.as_str().map(str::to_owned))
            .collect()
    };
    match text("do") {
        "look" => engine.look(command["on"] == true),
        "nudge" | "rescan" => engine.nudge(),
        "answer" => engine.answer(text("id"), command["accept"] == true),
        "cancel" => engine.cancel(text("id")),
        "send" => {
            let files = list("files").into_iter().map(PathBuf::from).collect();
            engine.send(text("id"), text("peer"), Payload::Files(files));
        }
        "send_urls" => engine.send(text("id"), text("peer"), Payload::Urls(list("urls"))),
        "ble_peer" => {
            let kind = command["type"].as_u64().unwrap_or(1) as u8;
            engine.found_bluetooth(text("id"), text("name"), kind, text("mac"));
        }
        "config" => {
            let values = &command["values"];
            let port = values["btProxyPort"]
                .as_u64()
                .and_then(|p| u16::try_from(p).ok());
            if let (Some(port), Some(token)) = (port, values["btProxyToken"].as_str()) {
                engine.set_proxy(port, token);
                let id = hex::encode(engine.endpoint_id());
                let body = json!({"port":bluetooth_port,"endpoint_id":id});
                engine.emit("bt_ready", body);
            }
        }
        _ => {}
    }
}
