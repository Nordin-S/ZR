mod capture;
mod gpu;
mod hyprland;
mod input;
mod nvenc;
mod probe;
mod stats;
mod stream;
mod wire;
mod wl;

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
        ["stream", target] => stream::run(target, stream::parse_port(None)?),
        ["stream", target, port] => stream::run(target, stream::parse_port(Some(port))?),
        ["point", target, u, v] => input::point(target, u.parse()?, v.parse()?, false),
        ["point", target, u, v, "click"] => input::point(target, u.parse()?, v.parse()?, true),
        _ => {
            eprintln!(
                "usage: zr-host probe\n       zr-host capture <identifier|app_id> [frames] [out.hevc]\n       zr-host stream <identifier|app_id> [port]\n       zr-host point <identifier|app_id> <u> <v> [click]"
            );
            std::process::exit(2);
        }
    }
}
