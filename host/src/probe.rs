//! `zr-host probe`: check the compositor offers what the capture path needs, and list windows with what the policy
//! makes of them.

use crate::apps;
use crate::hyprland;
use crate::policy::Policy;
use crate::status;
use crate::wl::Client;

/// Globals the P1 capture path depends on, with the minimum version we use.
const REQUIRED: &[(&str, u32)] = &[
    ("ext_foreign_toplevel_list_v1", 1),
    ("ext_foreign_toplevel_image_capture_source_manager_v1", 1),
    ("ext_image_copy_capture_manager_v1", 1),
    ("zwp_linux_dmabuf_v1", 4),
];

pub fn run() -> anyhow::Result<()> {
    let mut client = Client::connect()?;

    let mut missing = 0;
    for &(name, min) in REQUIRED {
        match client.global_version(name) {
            Some(v) if v >= min => println!("ok      {name} v{v}"),
            Some(v) => {
                println!("too old {name} v{v} (need v{min})");
                missing += 1;
            }
            None => {
                println!("missing {name}");
                missing += 1;
            }
        }
    }

    hyprland::plugin();

    let policy = Policy::load()?;
    if client.list_toplevels().is_ok() {
        println!(
            "\n{} windows (policy: {}):",
            client.state.toplevels.len(),
            policy.source
        );
        for t in &client.state.toplevels {
            let mark = if policy.allows(&t.app_id, &t.title) {
                "  "
            } else {
                "✗ "
            };
            println!("{mark}[{}] {} — {}", t.identifier, t.app_id, t.title);
        }
        println!("✗ = denied: never listed or captured for the headset");
    }
    println!("\nstatus modules:");
    status::print(|m| policy.shows_module(m));
    let apps = apps::scan(&policy);
    println!("\n{} apps in the launcher:", apps.len());
    for a in &apps {
        println!("  {} ({}; windows: {})", a.name, a.id, a.app_ids.join(", "));
    }

    anyhow::ensure!(missing == 0, "{missing} required protocol(s) unavailable");
    Ok(())
}
