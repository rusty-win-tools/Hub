// The classic modules' internal tests reference its window. Exercise their
// public API through the preview's binary tests, even under --all-targets.
#![cfg(not(test))]

extern crate self as pulse_ui;
pub mod store;
pub use store::save;

#[path = r"..\..\..\src"]
mod classic {
    pub mod catalog;
    pub mod handoff;
    #[path = "store.rs"]
    pub mod microsoft_store;
    pub mod packages;
    pub mod preferences;
}

pub use classic::{catalog, handoff, microsoft_store, packages, preferences};
