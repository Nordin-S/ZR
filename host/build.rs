fn main() {
    let header = "third_party/nvenc/nvEncodeAPI.h";
    println!("cargo:rerun-if-changed={header}");

    let out = std::path::PathBuf::from(std::env::var("OUT_DIR").unwrap()).join("nvenc.rs");
    bindgen::Builder::default()
        .header(header)
        .allowlist_type("NV_ENC.*|NVENC.*|_NV_ENC.*|GUID|PNV.*")
        .allowlist_var("NV_ENC.*|NVENC.*")
        .allowlist_function("NvEncodeAPI.*")
        // Rust enums would be UB for values the driver adds later; plain constants are safe.
        .default_enum_style(bindgen::EnumVariation::Consts)
        .prepend_enum_name(false)
        .derive_default(true)
        .generate()
        .expect("generating NVENC bindings")
        .write_to_file(out)
        .expect("writing NVENC bindings");
}
