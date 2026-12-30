use super::*;
use crate::{catalog::GROUPS, packages::native_arch};
use egui::*;

impl eframe::App for Hub {
    fn update(&mut self, ctx: &Context, _frame: &mut eframe::Frame) {
        self.poll();
        let dropped = p::dropped(ctx);
        if !dropped.is_empty() {
            self.add_files(dropped);
            self.tab = 3;
        }
        self.shell
            .nav(ctx, &mut self.tab, &NAV, "Ctrl+F   Search apps");
        let t = self.shell.t;
        TopBottomPanel::bottom("status")
            .show_separator_line(false)
            .frame(
                Frame::NONE
                    .fill(t.panel)
                    .inner_margin(Margin::symmetric(18, 10)),
            )
            .show(ctx, |ui| {
                ui.horizontal(|ui| {
                    if self.work.is_some() {
                        ui.spinner();
                    }
                    let count = self
                        .entries
                        .iter()
                        .filter(|s| s.installed.is_some())
                        .count();
                    let source = if self.portable.is_some() {
                        format!(
                            "{} updates",
                            self.entries.iter().filter(|s| s.update()).count()
                        )
                    } else {
                        "Microsoft Store".into()
                    };
                    ui.label(p::small(
                        t,
                        format!("{count} installed  /  {source}  /  {}", native_arch()),
                    ));
                    ui.separator();
                    ui.add(Label::new(p::small(t, &self.status)).truncate())
                        .on_hover_text(&self.status);
                });
            });
        p::body(t).show(ctx, |ui| {
            if let Some(e) = &self.prefs_issue {
                ui.colored_label(t.warning, e);
            }
            match self.tab {
                3 => self.handoff(ui),
                4 => self.settings(ui),
                _ => self.library(ui),
            }
        });
        if self.portable.is_some() {
            self.confirm(ctx);
        }
        self.shell.finish(ctx);
    }
}

impl Hub {
    fn store_button(&mut self, ui: &mut Ui, app: Product) -> bool {
        let label = if app.store_id().is_some() {
            "Open Microsoft Store"
        } else {
            "Search Microsoft Store"
        };
        let clicked = ui.button(label).clicked();
        if clicked && let Err(e) = store::Page::App(app).open() {
            self.shell.notice(e.to_string());
        }
        clicked
    }

    fn settings(&mut self, ui: &mut Ui) {
        let t = self.shell.t;
        ui.heading("Suite settings");
        ScrollArea::vertical().id_salt("settings").show(ui,|ui|{
            if self.portable.is_some() {
                p::panel(ui,t,|ui|{
                    ui.label(p::section("Appearance"));
                    ui.label(p::small(t,"Apply to managed Rusty apps on their next launch. Pulse and Hub keep their own appearance."));
                    ui.horizontal_wrapped(|ui|{
                        ui.selectable_value(&mut self.light,false,"Dark");
                        ui.selectable_value(&mut self.light,true,"Light");
                        ui.checkbox(&mut self.compact,"Compact sidebar");
                        let available=APPS.iter().zip(&self.entries).any(|(p,e)|e.installed.is_some()&&preferences::supports_theme(*p));
                        if ui.add_enabled(available && self.work.is_none(),Button::new("Apply to apps")).clicked(){
                            self.pending=Some(Change::Appearance);
                        }
                    });
                });
            }
            p::panel(ui,t,|ui|{
                ui.label(p::section("Launch shortcuts"));
                ui.label(p::small(t,"While Hub is open, press Ctrl+Alt+Shift and the key you assign. App-specific shortcuts do not change."));
                if !self.entries.iter().any(|e|e.installed.is_some()){
                    ui.label("Install an app, then choose Rescan in Apps to assign a shortcut.");
                }
                for (i,app) in APPS.iter().enumerate(){
                    if self.entries[i].installed.is_none(){continue;}
                    ui.push_id(app.name,|ui|{
                        ui.horizontal_wrapped(|ui|{
                            ui.add_sized([136.,p::CONTROL],Label::new(app.name).halign(Align::Min));
                            ui.label(p::small(t,"Ctrl+Alt+Shift +"));
                            let key=self.prefs.shortcuts.get(app.name).copied();
                            let mut chosen=key;
                            ComboBox::from_id_salt("key").width(94.).selected_text(key.map(|k|k.to_string()).unwrap_or("Off".into())).show_ui(ui,|ui|{
                                ui.selectable_value(&mut chosen,None,"Off");
                                for k in ('A'..='Z').chain('0'..='9'){ui.selectable_value(&mut chosen,Some(k),k.to_string());}
                            });
                            let retry=self.entries[i].key_issue.is_some() && ui.button("Retry").clicked();
                            if (chosen!=key||retry) && let Err(e)=self.set_key(ui.ctx(),i,chosen){self.shell.notice(e.to_string());}
                            if let Some(e)=&self.entries[i].key_issue {ui.colored_label(t.warning,e);}
                        });
                    });
                }
            });
            p::panel(ui,t,|ui|{
                if let Some(local) = &self.portable {
                    ui.label(p::section("Managed copies"));
                    ui.label(local.root().join("Rusty").join("apps").display().to_string());
                    ui.label(p::small(t,"Hub manages its own portable copies, not Store installations. To check private releases, install GitHub CLI and sign in with access to rusty-win-tools. No account is needed for local imports."));
                    ui.hyperlink_to("GitHub CLI","https://cli.github.com/");
                } else {
                    ui.label(p::section("Microsoft Store apps"));
                    ui.label(p::small(t,"Get apps and updates in Microsoft Store. Choose Rescan in Apps after an installation. Each app manages its own appearance. Uninstall apps in Windows Settings."));
                }
            });
        });
    }

    fn confirm(&mut self, ctx: &Context) {
        let Some(action) = self.pending.as_ref() else {
            return;
        };
        let (title,message,button)=match action{
            Change::Install(i,Source::Github(pkg))=>(
                format!("Install {} {}?",APPS[*i].name,pkg.version),
                format!("Download the Windows {} EXE ({}) from rusty-win-tools/{} and verify its GitHub SHA-256 digest. Only the managed copy will be replaced.",native_arch(),p::bytes(pkg.size),APPS[*i].name),"Install"),
            Change::Install(i,Source::Local(path))=>(
                format!("Import {}?",APPS[*i].name),
                format!("{}\n\nOnly import files you trust. Hub checks product metadata and architecture, not the publisher of a local file. This replaces the managed copy.",path.display()),"Import"),
            Change::Remove(i)=>(
                format!("Remove {}?",APPS[*i].name),
                "Only the executable installed by Hub and its launch shortcut will be removed. Your files and app preferences stay on this PC.".into(),"Remove"),
            Change::Appearance=>("Apply appearance?".into(),"Replace the theme and sidebar settings of all compatible managed apps on this PC.".into(),"Apply"),
        };
        let t = self.shell.t;
        let mut accepted = false;
        let close = p::dialog(ctx, t, &title, |ui| {
            ui.add(Label::new(message).wrap());
            ui.horizontal(|ui| {
                accepted = p::primary(ui, t, button).clicked();
                ui.button("Cancel").clicked() || accepted
            })
            .inner
        });
        if close
            && let Some(change) = self.pending.take()
            && accepted
            && let Err(e) = self.execute(ctx, change)
        {
            self.shell.notice(format!("{e:#}"));
        }
    }

    fn add_files(&mut self, paths: Vec<PathBuf>) {
        for path in paths {
            if path.is_file() && !self.files.contains(&path) {
                self.files.push(path);
            }
        }
    }

    fn handoff(&mut self, ui: &mut Ui) {
        let t = self.shell.t;
        p::header(ui, "File handoff", |ui| {
            if p::primary(ui, t, "Choose files").clicked()
                && let Some(paths) = rfd::FileDialog::new().pick_files()
            {
                self.add_files(paths);
            }
            if ui.button("Clear list").clicked() {
                self.files.clear();
            }
        });
        p::panel(ui, t, |ui| {
            ui.label(p::section("Collect, compress or send"));
            ui.label(p::small(t,"Drop files here. Each app opens the selected files for review. Only Relay can send them, after your confirmation."));
            ui.horizontal_wrapped(|ui| {
                for (i, app) in APPS
                    .iter()
                    .enumerate()
                    .filter(|(_, a)| matches!(a.name, "Shelf" | "Fit" | "Relay"))
                {
                    if self.entries[i].installed.is_some() {
                        if ui
                            .add_enabled(
                                !self.files.is_empty(),
                                Button::new(format!("Open in {}", app.name)),
                            )
                            .clicked()
                        {
                            self.launch(i, true);
                        }
                    } else if ui
                        .button(format!(
                            "{} {}",
                            if self.portable.is_some() {
                                "Get"
                            } else {
                                "Find"
                            },
                            app.name
                        ))
                        .clicked()
                    {
                        self.selected = i;
                        self.group = 0;
                        self.pinned_only = false;
                        self.query.clear();
                        self.tab = 0;
                    }
                }
            });
        });
        if self.files.is_empty() {
            p::empty(
                ui,
                t,
                "\u{e8e5}",
                "Drop files from Explorer",
                "The list stays in memory. Removing an item here never deletes the original.",
            );
        }
        let mut remove = None;
        ScrollArea::vertical().show(ui, |ui| {
            for (i, path) in self.files.iter().enumerate() {
                ui.horizontal(|ui| {
                    if p::glyph_button(ui, "\u{e711}", "Remove from list").clicked() {
                        remove = Some(i);
                    }
                    let title = path.display().to_string();
                    ui.add(Label::new(&title).truncate()).on_hover_text(title);
                });
            }
        });
        if let Some(i) = remove {
            self.files.remove(i);
        }
    }

    fn visible(&self) -> Vec<usize> {
        let query = self.query.trim().to_ascii_lowercase();
        let mut matches: Vec<_> = APPS
            .iter()
            .enumerate()
            .filter(|(i, p)| {
                let e = &self.entries[*i];
                (self.tab == 0 || e.installed.is_some())
                    && (!self.pinned_only || self.prefs.pinned.contains(p.name))
                    && (self.group == 0 || p.group == GROUPS[self.group])
                    && (query.is_empty()
                        || p.name.to_ascii_lowercase().contains(&query)
                        || p.detail.to_ascii_lowercase().contains(&query))
            })
            .map(|(i, _)| i)
            .collect();
        matches.sort_by_key(|&i| {
            (
                self.tab == 2 && !self.entries[i].update(),
                !self.prefs.pinned.contains(APPS[i].name),
            )
        });
        matches
    }

    fn library(&mut self, ui: &mut Ui) {
        let t = self.shell.t;
        let ctx = ui.ctx().clone();
        let title = if self.tab == 0 {
            "Rusty Hub"
        } else {
            NAV[self.tab].1
        };
        p::header(ui, title, |ui| {
            if self.portable.is_some() {
                let installed: Vec<_> = self
                    .entries
                    .iter()
                    .enumerate()
                    .filter_map(|(i, e)| e.installed.map(|_| i))
                    .collect();
                if ui
                    .add_enabled(
                        !installed.is_empty() && self.work.is_none(),
                        Button::new("Check installed"),
                    )
                    .on_hover_text("Check GitHub for updates to every managed copy")
                    .clicked()
                {
                    self.check(&ctx, installed);
                }
            } else if ui.button("Store updates").clicked()
                && let Err(e) = store::Page::Updates.open()
            {
                self.shell.notice(e.to_string());
            }
            if ui
                .button("Rescan")
                .on_hover_text("Refresh installed apps on this PC")
                .clicked()
            {
                self.rescan(&ctx);
            }
        });
        if self.tab == 2 {
            ui.label(p::small(
                t,
                if self.portable.is_some() {
                    "Available updates first. Select an app to review versions before installing."
                } else {
                    "These are installed versions. Choose Store updates to check for and install updates in Microsoft Store."
                },
            ));
        }
        ui.horizontal(|ui| {
            p::search(
                ui,
                &mut self.query,
                "Find an app or feature",
                ui.available_width() - 260.,
            );
            ComboBox::from_id_salt("group")
                .width(114.)
                .selected_text(GROUPS[self.group])
                .show_ui(ui, |ui| {
                    for (i, g) in GROUPS.iter().enumerate() {
                        ui.selectable_value(&mut self.group, i, *g);
                    }
                });
            ui.toggle_value(&mut self.pinned_only, "Pinned");
        });
        let ids = self.visible();
        if ids.is_empty() {
            let installed = self.entries.iter().any(|e| e.installed.is_some());
            let (title, detail) = if !installed && self.tab != 0 && self.portable.is_none() {
                (
                    "No Store apps found",
                    "Browse Apps to find a listing in Microsoft Store. Choose Rescan after installation.",
                )
            } else if !installed && self.tab != 0 {
                (
                    "No managed apps",
                    "Choose an app to install a GitHub release or import a trusted EXE.",
                )
            } else {
                ("No matches", "Try a different category or search term.")
            };
            p::empty(ui, t, "\u{e721}", title, detail);
            if p::primary(ui, t, "Show all apps").clicked() {
                self.query.clear();
                self.pinned_only = false;
                self.group = 0;
                self.tab = 0;
            }
            return;
        }
        if !ids.contains(&self.selected) {
            self.selected = ids[0];
        }
        let width = (ui.available_width() * 0.53).clamp(320., 650.);
        ui.horizontal_top(|ui| {
            ui.allocate_ui_with_layout(
                vec2(width, ui.available_height()),
                Layout::top_down(Align::Min),
                |ui| {
                    ScrollArea::vertical()
                        .id_salt("apps")
                        .auto_shrink([false, false])
                        .show_rows(ui, 62., ids.len(), |ui, range| {
                            for &i in &ids[range] {
                                let app = APPS[i];
                                let e = &self.entries[i];
                                let state = if e.update() {
                                    "Update"
                                } else if e.installed.is_some() {
                                    "Installed"
                                } else {
                                    app.group
                                };
                                let pin = if self.prefs.pinned.contains(app.name) {
                                    "Pinned  /  "
                                } else {
                                    ""
                                };
                                let label = format!("{}    {pin}{state}", app.name);
                                let row = p::item(
                                    ui,
                                    t,
                                    e.icon.as_ref().map(TextureHandle::id),
                                    &label,
                                    app.detail,
                                    self.selected == i,
                                )
                                .on_hover_text(app.detail);
                                if row.clicked() || row.secondary_clicked() {
                                    self.selected = i;
                                }
                                if row.double_clicked() && self.entries[i].installed.is_some() {
                                    self.launch(i, false);
                                }
                                row.context_menu(|ui| {
                                    if self.entries[i].installed.is_some()
                                        && ui.button("Open").clicked()
                                    {
                                        self.launch(i, false);
                                        ui.close();
                                    }
                                    if ui
                                        .button(if pin.is_empty() {
                                            "Pin to top"
                                        } else {
                                            "Unpin"
                                        })
                                        .clicked()
                                    {
                                        if let Err(e) = self.toggle_pin(app) {
                                            self.shell.notice(e.to_string());
                                        }
                                        ui.close();
                                    }
                                    if self.portable.is_none() {
                                        if self.store_button(ui, app) {
                                            ui.close();
                                        }
                                    } else if ui
                                        .add_enabled(
                                            self.work.is_none(),
                                            Button::new("Check release"),
                                        )
                                        .clicked()
                                    {
                                        self.check(&ctx, vec![i]);
                                        ui.close();
                                    }
                                });
                            }
                        });
                },
            );
            ui.add_space(8.);
            ui.vertical(|ui| {
                ScrollArea::vertical().id_salt("detail").show(ui, |ui| {
                    self.details(ui, self.selected);
                });
            });
        });
    }

    fn details(&mut self, ui: &mut Ui, i: usize) {
        let t = self.shell.t;
        let app = APPS[i];
        let installed = self.entries[i].installed;
        let latest = self.entries[i].latest.clone();
        let ctx = ui.ctx().clone();
        p::panel(ui, t, |ui| {
            ui.horizontal_wrapped(|ui| {
                if let Some(icon) = &self.entries[i].icon {
                    ui.image((icon.id(), vec2(44., 44.)));
                }
                ui.heading(app.name);
            });
            ui.label(app.detail);
            let pinned = self.prefs.pinned.contains(app.name);
            ui.horizontal_wrapped(|ui| {
                if installed.is_some() && p::primary(ui, t, "Open").clicked() {
                    self.launch(i, false);
                }
                if ui
                    .button(if pinned { "Unpin" } else { "Pin to top" })
                    .clicked()
                    && let Err(e) = self.toggle_pin(app)
                {
                    self.shell.notice(e.to_string());
                }
            });
            ui.separator();
            let Some(local) = self.portable.as_ref() else {
                if let Some(e) = &self.entries[i].issue {
                    ui.colored_label(t.warning, format!("Could not check installation: {e}"));
                } else {
                    p::property(
                        ui,
                        t,
                        "Installed",
                        &installed
                            .map(|v| v.to_string())
                            .unwrap_or("Not installed".into()),
                    );
                }
                self.store_button(ui, app);
                if app.store_id().is_none() {
                    ui.label(p::small(t, "This app may not be available yet. Check the publisher is Own Apps before installing."));
                }
                ui.label(p::small(t, "Microsoft Store handles installation and updates. Choose Rescan after installing."));
                return;
            };
            let target = packages::target(local, app);
            p::property(
                ui,
                t,
                "Installed",
                &installed
                    .map(|v| v.to_string())
                    .unwrap_or("Not managed".into()),
            );
            p::property(
                ui,
                t,
                "Latest",
                &latest
                    .as_ref()
                    .map(|pkg| pkg.version.to_string())
                    .unwrap_or("Not checked".into()),
            );
            if let Some(e) = &self.entries[i].issue {
                ui.colored_label(t.warning, e);
            }
            ui.add_enabled_ui(self.work.is_none(), |ui| {
                if let Some(pkg) = latest {
                    if installed.is_none_or(|v| pkg.version > v) {
                        let label = if installed.is_some() {
                            "Update"
                        } else {
                            "Install"
                        };
                        if p::primary(ui, t, &format!("{label} {}", pkg.version)).clicked() {
                            self.pending = Some(Change::Install(i, Source::Github(pkg)));
                        }
                    } else {
                        ui.label(p::small(t, "No newer stable version."));
                    }
                }
                ui.horizontal_wrapped(|ui| {
                    if ui
                        .button("Check GitHub")
                        .on_hover_text("Use the signed-in GitHub CLI")
                        .clicked()
                    {
                        self.check(&ctx, vec![i]);
                    }
                    if ui.button("Import EXE").clicked()
                        && let Some(file) = rfd::FileDialog::new()
                            .add_filter("Windows app", &["exe"])
                            .pick_file()
                    {
                        self.pending = Some(Change::Install(i, Source::Local(file)));
                    }
                });
                if installed.is_some() {
                    ui.horizontal_wrapped(|ui| {
                        if ui.button("Show file").clicked()
                            && let Err(e) = p::native::reveal(&target)
                        {
                            self.shell.notice(e.to_string());
                        }
                        if ui.button("Remove").clicked() {
                            self.pending = Some(Change::Remove(i));
                        }
                    });
                }
            });
            ui.hyperlink_to(
                "Release page",
                format!(
                    "https://github.com/rusty-win-tools/{}/releases/latest",
                    app.name
                ),
            );
        });
    }
}
