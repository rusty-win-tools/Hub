use super::*;
use crate::catalog::GROUPS;
use egui::*;

impl eframe::App for Hub {
    fn update(&mut self, ctx: &Context, _frame: &mut eframe::Frame) {
        self.poll();
        let dropped = p::dropped(ctx);
        if !dropped.is_empty() && self.pending.is_none() {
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
                        match self.entries.iter().filter(|s| s.update()).count() {
                            1 => "1 update".into(),
                            n => format!("{n} updates"),
                        }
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
                    ui.label(p::small(t,"Apply to managed Rusty apps on their next launch. Bar, Pulse and Hub keep their own appearance."));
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
                    ui.label("Install an app, then return to Apps and refresh the list to assign a shortcut.");
                }
                for (i,app) in APPS.iter().enumerate(){
                    if self.entries[i].installed.is_none(){continue;}
                    ui.push_id(app.name,|ui|{
                        ui.horizontal_wrapped(|ui|{
                            ui.add_sized([174.,p::CONTROL],Label::new(app.title).halign(Align::Min).truncate()).on_hover_text(app.title);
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
        let t = self.shell.t;
        let mut accepted = false;
        let modal=Modal::new("review".into())
            .frame(p::card(t).inner_margin(22).shadow(ctx.style().visuals.popup_shadow))
            .show(ctx,|ui| {
                ui.set_width(408.);
                let (index,button)=match action {
                    Change::Install(i,Source::Github(_)) => (Some(*i),if self.entries[*i].installed.is_some() {"Update"} else {"Install"}),
                    Change::Install(i,Source::Local(_)) => (Some(*i),"Import"),
                    Change::Remove(i) => (Some(*i),"Remove"),
                    Change::Appearance => (None,"Apply"),
                };
                if let Some(i)=index {
                    ui.horizontal(|ui| {
                        if let Some(icon)=&self.entries[i].icon {
                            ui.image((icon.id(),vec2(48.,48.)));
                            ui.add_space(4.);
                        }
                        ui.vertical(|ui| {
                            ui.spacing_mut().item_spacing.y=3.;
                            ui.label(RichText::new(format!("{button} {}?",APPS[i].title)).font(p::bold(21.)));
                            ui.label(p::small(t,APPS[i].detail));
                        });
                    });
                } else {
                    ui.label(p::section("Apply appearance?"));
                }
                ui.add_space(4.);
                match action {
                    Change::Install(i,Source::Github(pkg)) => {
                        let current=self.entries[*i].installed;
                        Frame::NONE.fill(t.base).inner_margin(14).corner_radius(10).show(ui,|ui| {
                            ui.set_min_width(ui.available_width());
                            ui.spacing_mut().item_spacing.y=5.;
                            let version=match current {
                                Some(old)=>format!("{old}  \u{2192}  {}", pkg.version),
                                None=>pkg.version.to_string(),
                            };
                            p::property(ui,t,"Version",&version);
                            let arch=if native_arch()=="arm64" {"ARM64"}else{"x64"};
                            p::property(ui,t,"Download",&format!("{}  \u{00b7}  Windows {arch}",p::bytes(pkg.size)));
                            p::property(ui,t,"GitHub",&format!("rusty-win-tools/{}",APPS[*i].name));
                        });
                        ui.horizontal_top(|ui| {
                            ui.label(RichText::new("\u{e83d}").font(p::symbol(16.)).color(t.series[0]));
                            ui.add(Label::new(p::small(t,"Hub verifies the SHA-256 checksum, app name, version and architecture before installing.")).wrap());
                        });
                        if current.is_some() {
                            ui.label(p::small(t,"Close the app first. Only the copy in Hub will be replaced. Your files and settings stay on this PC."));
                        }
                    }
                    Change::Install(_,Source::Local(path)) => {
                        let path=path.display().to_string();
                        ui.add(Label::new(&path).truncate()).on_hover_text(&path);
                        ui.label("Import a trusted ZIP with SHA256SUMS.txt beside it, or a standalone legacy EXE. Hub checks the app and architecture, not the publisher. This replaces only the managed copy.");
                    }
                    Change::Remove(_) => {
                        ui.label("Only the app installed by Hub and its launch shortcut will be removed. Your files and preferences stay on this PC.");
                    }
                    Change::Appearance => {
                        ui.label("Replace the theme and sidebar settings of all compatible managed apps on this PC.");
                    }
                }
                ui.separator();
                ui.with_layout(Layout::right_to_left(Align::Center),|ui| {
                    let primary = Button::new(RichText::new(button).font(p::bold(p::BODY)).color(t.contrast))
                        .fill(if matches!(action,Change::Remove(_)){t.danger}else{t.accent}).stroke(Stroke::NONE);
                    accepted=ui.add_sized([104.,38.],primary).clicked();
                    ui.add_sized([90.,38.],Button::new("Cancel")).clicked()
                }).inner
            });
        if (accepted || modal.inner || modal.should_close())
            && let Some(change) = self.pending.take()
            && accepted
            && let Err(e) = self.execute(ctx, change)
        {
            self.shell.notice(format!("{e:#}"));
        }
    }

    pub(super) fn add_files(&mut self, paths: Vec<PathBuf>) {
        let mut skipped = 0;
        for path in paths {
            if let Ok(item) = handoff::Item::open(&path) {
                if let Some(old) = self.files.iter_mut().find(|old| old.path == item.path) {
                    *old = item;
                    continue;
                }
                if self.files.len() < handoff::LIMIT {
                    self.files.push(item);
                    continue;
                }
            }
            skipped += 1;
        }
        if skipped > 0 {
            self.shell.notice(format!(
                "Skipped {skipped}. Choose up to {} accessible local files or folders.",
                handoff::LIMIT
            ));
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
            if ui.button("Add folder").clicked()
                && let Some(path) = rfd::FileDialog::new().pick_folder()
            {
                self.add_files(vec![path]);
            }
            if ui.button("Clear list").clicked() {
                self.files.clear();
                self.destination.clear();
            }
        });
        if self.files.is_empty() {
            p::empty(
                ui,
                t,
                "\u{e8e5}",
                "Drop files or folders from Explorer",
                "Select up to 64 local items. Hub will suggest apps for that selection. Removing an item here never deletes the original.",
            );
            return;
        }
        ui.horizontal_wrapped(|ui| {
            ui.label(p::section(match self.files.len() {
                1 => "1 item".to_string(),
                count => format!("{count} items"),
            }));
            for (label, value) in [("Select all", true), ("None", false)] {
                if ui.small_button(label).clicked() {
                    for item in &mut self.files {
                        item.selected = value;
                    }
                }
            }
            ui.label(p::small(t, "Only checked items are passed to the app."));
        });
        let mut remove = None;
        ScrollArea::vertical()
            .id_salt("selection")
            .max_height((ui.available_height() * 0.33).clamp(84., 210.))
            .show(ui, |ui| {
                for (i, item) in self.files.iter_mut().enumerate() {
                    ui.push_id(i, |ui| {
                        ui.horizontal(|ui| {
                            ui.checkbox(&mut item.selected, "");
                            if p::glyph_button(ui, "\u{e711}", "Remove from list").clicked() {
                                remove = Some(i);
                            }
                            let title = item.path.display().to_string();
                            ui.add(Label::new(&title).truncate()).on_hover_text(title);
                        })
                    });
                }
            });
        if let Some(i) = remove {
            self.files.remove(i);
        }
        let selected: Vec<_> = self.files.iter().filter(|item| item.selected).collect();
        if selected.is_empty() {
            ui.label("Check at least one item to find apps.");
            return;
        }
        ui.separator();
        ui.horizontal_wrapped(|ui| {
            ui.label(p::section(format!("Open {} selected in", selected.len())));
            p::search(ui, &mut self.destination, "Find a destination", 240.);
        });
        ui.label(p::small(t,"Suggestions use names and file types. Close an already-running app first. The app checks contents and may import local copies."));
        let mut options = APPS
            .iter()
            .enumerate()
            .filter_map(|(i, app)| {
                if !app.handoff_matches(&self.destination) {
                    return None;
                }
                let route = handoff::route(app.name, &selected)?;
                let ready = self.entries[i].installed.is_some_and(|v| route.ready(v));
                Some((i, ready))
            })
            .collect::<Vec<_>>();
        options.sort_by_key(|&(i, ready)| {
            (
                !ready,
                !self.prefs.pinned.contains(APPS[i].name),
                APPS[i].title,
            )
        });
        if options.is_empty() {
            ui.label("No matching destination. Try a single item or a different search.");
        }
        ScrollArea::vertical()
            .id_salt("destinations")
            .auto_shrink([false, false])
            .show(ui, |ui| {
                for (i, ready) in options {
                    let app = APPS[i];
                    ui.push_id(app.name, |ui| {
                        ui.horizontal(|ui| {
                            if let Some(icon) = &self.entries[i].icon {
                                ui.image((icon.id(), vec2(30., 30.)));
                            }
                            let button = if ready {
                                "Open"
                            } else if self.portable.is_none() {
                                "Find"
                            } else if self.entries[i].installed.is_some() {
                                "Update"
                            } else {
                                "Get"
                            };
                            if ui
                                .add_sized([80., p::CONTROL], Button::new(button))
                                .on_hover_text(format!("{button} {}", app.title))
                                .clicked()
                            {
                                if ready {
                                    self.launch(i, true);
                                } else {
                                    self.selected = i;
                                    self.group = 0;
                                    self.pinned_only = false;
                                    self.query.clear();
                                    self.tab = 0;
                                }
                            }
                            ui.vertical(|ui| {
                                ui.label(RichText::new(app.title).font(p::bold(p::BODY)));
                                let detail = app.handoff_detail();
                                ui.add(Label::new(p::small(t, detail)).truncate())
                                    .on_hover_text(detail);
                            });
                        });
                    });
                }
            });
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
                    && p.matches(&query)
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
        let portable = self.portable.is_some();
        let busy = self.work.is_some() || self.pending.is_some();
        let scanning = self
            .entries
            .iter()
            .any(|e| matches!(e.release, Release::Checking));
        let f5 = !busy && ctx.input_mut(|i| i.consume_key(Modifiers::NONE, Key::F5));
        p::header(ui, title, |ui| {
            let (label, tip) = if portable {
                (
                    "Rescan all",
                    "Refresh local copies and check GitHub for every app, including apps not installed yet (F5)",
                )
            } else {
                ("Rescan", "Refresh installed Microsoft Store apps (F5)")
            };
            let rescan = ui
                .add_enabled_ui(!busy, |ui| {
                    p::primary(ui, t, if scanning { "Checking..." } else { label })
                })
                .inner;
            if rescan.on_hover_text(tip).clicked() || f5 {
                self.rescan(&ctx);
            }
            if !portable
                && ui.button("Store updates").clicked()
                && let Err(e) = store::Page::Updates.open()
            {
                self.shell.notice(e.to_string());
            }
            if portable {
                let count = self
                    .entries
                    .iter()
                    .filter(|e| matches!(e.release, Release::Available(_)))
                    .count();
                let note = if scanning {
                    "Looking up releases on GitHub".to_string()
                } else if self
                    .entries
                    .iter()
                    .all(|e| matches!(e.release, Release::Unchecked))
                {
                    format!("Find versions for all {} apps on GitHub", APPS.len())
                } else {
                    match count {
                        1 => "1 GitHub release found".to_string(),
                        _ => format!("{count} GitHub releases found"),
                    }
                };
                ui.add(Label::new(p::small(t, note)).truncate());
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
                    "Use Rescan all to find releases, or choose an app to install or import.",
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
        let width = (ui.available_width() * 0.55).clamp(320., 680.);
        let height = p::item_height(width);
        ui.horizontal_top(|ui| {
            ui.allocate_ui_with_layout(
                vec2(width, ui.available_height()),
                Layout::top_down(Align::Min),
                |ui| {
                    ScrollArea::vertical()
                        .id_salt("apps")
                        .auto_shrink([false, false])
                        .show_rows(ui, height, ids.len(), |ui, range| {
                            for &i in &ids[range] {
                                let app = APPS[i];
                                let e = &self.entries[i];
                                let pinned = self.prefs.pinned.contains(app.name);
                                let mut chips = vec![(app.group, t.sub)];
                                if pinned {
                                    chips.push(("Pinned", t.accent));
                                }
                                if e.update() {
                                    chips.push(("Update available", t.warning));
                                } else if e.installed.is_some() {
                                    chips.push(("Installed", t.series[0]));
                                } else if matches!(e.release, Release::Unavailable(_)) {
                                    chips.push(("Unavailable", t.warning));
                                }
                                let action = e.offer().map(|_| {
                                    if e.installed.is_some() {
                                        "Update"
                                    } else {
                                        "Install"
                                    }
                                });
                                let (row, quick) = p::item(
                                    ui,
                                    t,
                                    p::Item {
                                        height,
                                        icon: e.icon.as_ref().map(TextureHandle::id),
                                        title: app.title,
                                        detail: app.detail,
                                        chips: &chips,
                                        selected: self.selected == i,
                                        action,
                                        enabled: !busy,
                                    },
                                );
                                if let (Some(button), Some(package)) = (quick, e.offer())
                                    && button
                                        .on_hover_text(format!(
                                            "Review {} {} ({})",
                                            app.title,
                                            package.version,
                                            p::bytes(package.size)
                                        ))
                                        .clicked()
                                {
                                    self.selected = i;
                                    self.review_install(&ctx, i);
                                }
                                let row = row.on_hover_text(app.detail);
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
                                        .button(if !pinned { "Pin to top" } else { "Unpin" })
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
                                        self.check(&ctx, i, false);
                                        ui.close();
                                    }
                                });
                            }
                        });
                },
            );
            ui.add_space(8.);
            ui.vertical(|ui| {
                ScrollArea::vertical()
                    .id_salt(("detail", self.selected))
                    .show(ui, |ui| {
                        self.details(ui, self.selected);
                    });
            });
        });
    }

    fn details(&mut self, ui: &mut Ui, i: usize) {
        let t = self.shell.t;
        let app = APPS[i];
        let installed = self.entries[i].installed;
        let ctx = ui.ctx().clone();
        p::panel(ui, t, |ui| {
            ui.horizontal(|ui| {
                if let Some(icon) = &self.entries[i].icon {
                    ui.image((icon.id(), vec2(48., 48.)));
                }
                ui.vertical(|ui| {
                    ui.spacing_mut().item_spacing.y = 3.;
                    ui.label(RichText::new(app.title).font(p::bold(21.)));
                    ui.label(p::small(t, app.group));
                });
            });
            ui.label(app.detail);
            let pinned = self.prefs.pinned.contains(app.name);
            ui.horizontal_wrapped(|ui| {
                let offer = self.entries[i].offer().is_some();
                if self.portable.is_some() && (installed.is_none() || offer) {
                    let label = if installed.is_some() {
                        "Update"
                    } else if matches!(self.entries[i].release, Release::Unavailable(_)) {
                        "Retry"
                    } else {
                        "Install"
                    };
                    let btn = ui
                        .add_enabled_ui(self.work.is_none(), |ui| p::primary(ui, t, label))
                        .inner;
                    if btn
                        .on_hover_text("Review the latest GitHub release before downloading")
                        .clicked()
                    {
                        self.review_install(&ctx, i);
                    }
                }
                if installed.is_some() {
                    let open = if offer {
                        ui.button("Open")
                    } else {
                        p::primary(ui, t, "Open")
                    };
                    if open.clicked() {
                        self.launch(i, false);
                    }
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
            ui.scope(|ui| {
                ui.spacing_mut().item_spacing.y = 4.;
                p::property(
                    ui,
                    t,
                    "In Hub",
                    &installed
                        .map(|v| v.to_string())
                        .unwrap_or("Not installed".into()),
                );
                let latest = match &self.entries[i].release {
                    Release::Available(pkg) => pkg.version.to_string(),
                    Release::Unchecked => "Not checked".into(),
                    Release::Checking => "Checking...".into(),
                    Release::Unavailable(_) => "Unavailable".into(),
                };
                p::property(ui, t, "GitHub", &latest);
                if let Some(pkg) = self.entries[i].offer() {
                    p::property(
                        ui,
                        t,
                        "Download",
                        &format!(
                            "{}  \u{00b7}  Windows {}",
                            p::bytes(pkg.size),
                            native_arch()
                        ),
                    );
                }
            });
            match &self.entries[i].release {
                Release::Unavailable(message) => {
                    ui.colored_label(t.warning, message);
                }
                Release::Available(pkg) if installed.is_some_and(|v| v >= pkg.version) => {
                    ui.label(p::small(t, "No newer stable version."));
                }
                Release::Unchecked => {
                    let hint = if installed.is_some() {
                        "Choose Check release for this app, or Rescan all to check the entire library."
                    } else {
                        "Install checks just this app and asks before downloading. Rescan all checks every app on GitHub."
                    };
                    ui.label(p::small(t, hint));
                }
                _ => {}
            }
            if let Some(e) = &self.entries[i].issue {
                ui.colored_label(t.warning, e);
            }
            ui.add_enabled_ui(self.work.is_none(), |ui| {
                ui.horizontal_wrapped(|ui| {
                    if ui
                        .button("Check release")
                        .on_hover_text("Refresh just this app using GitHub CLI")
                        .clicked()
                    {
                        self.check(&ctx, i, false);
                    }
                    if ui.button("Import ZIP or EXE").clicked()
                        && let Some(file) = rfd::FileDialog::new()
                            .add_filter("Windows app", &["zip", "exe"])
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
