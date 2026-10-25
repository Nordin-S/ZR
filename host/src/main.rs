mod capture;
mod gpu;
mod nvenc;
mod probe;
mod stats;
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
        _ => {
            eprintln!(
                "usage: zr-host probe\n       zr-host capture <identifier|app_id> [frames] [out.hevc]"
            );
            std::process::exit(2);
        }
    }
}
