mod apps;
mod capture;
mod companion;
mod digest;
mod environment;
mod gpu;
mod herdr;
mod hyprland;
mod input;
mod keymap;
mod layout;
mod listen;
mod memory;
mod notifications;
mod nvenc;
mod ollama;
mod plan;
mod policy;
mod probe;
mod router;
mod routes;
mod scene;
mod secure;
mod small;
mod stats;
mod status;
mod stream;
mod theme;
mod tray;
mod voice;
mod windows;
mod wire;
mod wl;
mod zr0;

fn main() -> anyhow::Result<()> {
    let args: Vec<String> = std::env::args().skip(1).collect();
    match args
        .iter()
        .map(String::as_str)
        .collect::<Vec<_>>()
        .as_slice()
    {
        ["probe"] => probe::run(),
        ["capture", target] => capture::run(target, 300, None),
        ["capture", target, frames] => capture::run(target, frames.parse()?, None),
        ["capture", target, frames, out] => capture::run(target, frames.parse()?, Some(out)),
        ["stream", rest @ ..] => {
            let (targets, port) = stream::parse_args(rest)?;
            stream::run(policy::Policy::load()?, targets, port)
        }
        // The pairing key's file, made if there's none yet: what `dev.sh pair` pushes to the headset.
        ["pair"] => {
            secure::key()?;
            println!("{}", secure::key_path()?.display());
            Ok(())
        }
        ["point", target, u, v] => input::point(target, u.parse()?, v.parse()?, false),
        ["point", target, u, v, "click"] => input::point(target, u.parse()?, v.parse()?, true),
        ["scroll", target, u, v, units] => {
            input::scroll_at(target, u.parse()?, v.parse()?, units.parse()?)
        }
        ["type", target, text] => input::type_into(target, text),
        ["keys", target, combos @ ..] if !combos.is_empty() => input::keys_into(target, combos),
        ["route-label"] => routes::label(100, "user"),
        ["route-label", n] => routes::label(n.parse()?, "user"),
        ["route-label", n, "--by", by @ ("user" | "claude")] => routes::label(n.parse()?, by),
        ["route-eval"] => routes::eval(),
        ["route-bench"] => routes::bench(60, None),
        ["route-bench", secs] => routes::bench(secs.parse()?, None),
        ["route-bench", secs, "--ab", turn] => routes::bench(secs.parse()?, Some(turn.parse()?)),
        _ => {
            eprintln!(
                "usage: zr-host probe\n       zr-host capture <identifier|app_id> [frames] [out.hevc]\n       zr-host stream [<identifier|app_id>...] [--port N]\n       zr-host point <identifier|app_id> <u> <v> [click]\n       zr-host scroll <identifier|app_id> <u> <v> <units>\n       zr-host type <identifier|app_id> <text>\n       zr-host keys <identifier|app_id> <combo>...\n       zr-host pair\n       zr-host route-label [n [--by user|claude]]\n       zr-host route-eval\n       zr-host route-bench [secs] [--ab secs]"
            );
            std::process::exit(2);
        }
    }
}
