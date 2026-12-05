fn main() {
    println!("cargo:rerun-if-env-changed=ROOMFLOW_SOURCE_SHA");
    let source = std::env::var("ROOMFLOW_SOURCE_SHA").expect("Explicit source identity required");
    assert!(source.len() == 40 && source.bytes().all(|b| b.is_ascii_hexdigit()));
    println!("cargo:rustc-env=ROOMFLOW_SOURCE_SHA={source}");
}
