using System.ComponentModel;

namespace RapidFireKeys.Views
{
    // The one place to change which keys rapid-fire in which apps, and the app's
    // own settings. Import/Export move all of it to and from a file.
    //
    // Works on a copy: nothing reaches the settings file or the running app until
    // Save, and Cancel leaves both exactly as they were.
    internal sealed class SettingsForm : Form
    {
        // One row in the hotkey grid. Shift/Ctrl/Alt are the modifiers people
        // actually use; any other modifier an old hand-written CONFIG.json asks for is
        // carried through untouched in Extra rather than dropped on save.
        sealed class HotkeyRow
        {
            public string Key { get; set; } = "";
            public bool Shift { get; set; }
            public bool Ctrl { get; set; }
            public bool Alt { get; set; }
            public List<string> Extra { get; } = new();
        }

        sealed class AppEntry
        {
            public string Process { get; set; } = "";
            public BindingList<HotkeyRow> Hotkeys { get; } = new();
            public override string ToString() => Process;
        }

        readonly Preferences preferences;
        readonly Action<Dictionary<string, List<KeyBinding>>> applyBindings;
        readonly Action<IWin32Window> checkForUpdates;
        readonly Action<IWin32Window>? openSponsor;

        readonly BindingList<AppEntry> apps = new();

        readonly ListBox appList = new();
        readonly DataGridView grid = new();
        readonly GroupBox hotkeyGroup = new ThemedGroupBox();
        readonly Label hotkeyHint = new();
        readonly Button removeAppButton = new();
        readonly Button addHotkeyButton = new();
        readonly Button removeHotkeyButton = new();
        readonly CheckBox autoUpdateCheck = new();
        readonly ComboBox themeBox = new();
        bool saved;
        readonly Label warningLabel = new();

        // The ✕ at the start of each hotkey row, and the row the mouse is over it on
        readonly DataGridViewTextBoxColumn removeColumn = new();
        int hoveredRemoveRow = -1;

        readonly ContextMenuStrip hotkeyMenu = new();
        readonly ToolStripMenuItem removeHotkeyMenuItem = new();
        static readonly Color RemoveHoverColor = Color.FromArgb(196, 43, 28);

        readonly ContextMenuStrip appMenu = new();

        // Removals that Undo (button or Ctrl+Z) can put back, newest last. Each one
        // remembers where its rows sat, so they return to the same place.
        abstract record Removal(string Description);
        sealed record HotkeysRemoval(AppEntry App, List<(int Index, HotkeyRow Row)> Rows, string Description) : Removal(Description);
        sealed record AppRemoval(AppEntry App, int Index, string Description) : Removal(Description);

        readonly Stack<Removal> undoStack = new();
        readonly Button undoButton = new();
        readonly ToolTip undoToolTip = new();

        // The grid stores the key's saved name and shows a friendlier label
        sealed record KeyChoice(string Name, string Label);

        static readonly KeyChoice[] keyChoices = Enum.GetValues<Keys>()
            .Select(k => new KeyChoice(k.ToString(), Describe(k)))
            .ToArray();

        internal static string Describe(Keys key) => key switch
        {
            Keys.LButton => "Left mouse button",
            Keys.RButton => "Right mouse button",
            Keys.MButton => "Middle mouse button",
            Keys.XButton1 => "Mouse button 4 (back)",
            Keys.XButton2 => "Mouse button 5 (forward)",
            Keys.Back => "Backspace",
            Keys.Esc => "Escape",
            Keys.Apps => "Menu",
            Keys.LWin => "Left Windows",
            Keys.RWin => "Right Windows",
            Keys.Multiply => "Numpad *",
            Keys.Add => "Numpad +",
            Keys.Subtract => "Numpad -",
            Keys.Decimal => "Numpad .",
            Keys.Divide => "Numpad /",
            >= Keys.D0 and <= Keys.D9 => ((char)('0' + (key - Keys.D0))).ToString(),
            >= Keys.Numpad0 and <= Keys.Numpad9 => $"Numpad {key - Keys.Numpad0}",
            _ => key.ToString(),
        };

        public SettingsForm(
            Preferences preferences,
            Action<Dictionary<string, List<KeyBinding>>> applyBindings,
            Action<IWin32Window> checkForUpdates,
            Action<IWin32Window>? openSponsor)
        {
            this.preferences = preferences;
            this.applyBindings = applyBindings;
            this.checkForUpdates = checkForUpdates;
            this.openSponsor = openSponsor;

            Text = "RapidFireKeys Settings";
            Icon = Form1.LoadTrayIcon();
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96F, 96F);
            Font = new Font("Segoe UI", 9F);
            ClientSize = new Size(720, 540);
            MinimumSize = new Size(620, 460);
            ShowInTaskbar = true;

            BuildLayout();
            Theme.Attach(this);
        }

        // Loaded here rather than in the constructor: the app list is data-bound,
        // and binding does not fill a ListBox until its window exists
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            LoadCurrentConfig();
        }

        // A theme previewed but not saved goes back to the saved one
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (!saved) Theme.Mode = preferences.Theme;
            base.OnFormClosed(e);
        }

        void BuildLayout()
        {
            // Warning strip, only shown when the settings file could not be read
            warningLabel.Dock = DockStyle.Top;
            warningLabel.AutoSize = false;
            warningLabel.Height = 40;
            warningLabel.Padding = new Padding(8, 4, 8, 4);
            warningLabel.BackColor = Color.FromArgb(255, 244, 206);
            warningLabel.ForeColor = Color.FromArgb(90, 60, 0);
            warningLabel.Visible = false;

            var body = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 2,
                Padding = new Padding(10, 10, 10, 0),
            };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            body.Controls.Add(BuildAppsGroup(), 0, 0);
            body.Controls.Add(BuildHotkeysGroup(), 1, 0);

            var generalGroup = BuildGeneralGroup();
            body.Controls.Add(generalGroup, 0, 1);
            body.SetColumnSpan(generalGroup, 2);

            Controls.Add(body);
            Controls.Add(warningLabel);
            Controls.Add(BuildFooter());
        }

        GroupBox BuildAppsGroup()
        {
            var group = new ThemedGroupBox { Text = "Apps", Dock = DockStyle.Fill, Padding = new Padding(8) };

            appList.Dock = DockStyle.Fill;
            appList.IntegralHeight = false;
            appList.DataSource = apps;
            appList.SelectedIndexChanged += (_, _) => ShowSelectedApp();
            appList.KeyDown += (_, e) =>
            {
                if (e.KeyCode == System.Windows.Forms.Keys.Delete)
                {
                    RemoveApp();
                    e.Handled = true;
                }
            };

            // Right-click an app to work on it; right-click empty space to add one
            appList.MouseDown += (_, e) =>
            {
                if (e.Button != MouseButtons.Right) return;
                int index = appList.IndexFromPoint(e.Location);
                if (index >= 0) appList.SelectedIndex = index;
            };

            var addAppMenuItem = new ToolStripMenuItem("Add app...", null, (_, _) => AddApp());
            var addHotkeyToAppMenuItem = new ToolStripMenuItem("Add hotkey...", null, (_, _) => AddHotkey());
            var removeAppMenuItem = new ToolStripMenuItem("Remove app", null, (_, _) => RemoveApp()) { ShortcutKeyDisplayString = "Del" };
            var appMenuSeparator = new ToolStripSeparator();
            appMenu.Items.AddRange(new ToolStripItem[] { addHotkeyToAppMenuItem, removeAppMenuItem, appMenuSeparator, addAppMenuItem });
            appMenu.Opening += (_, _) =>
            {
                var point = appList.PointToClient(Cursor.Position);
                bool onApp = appList.IndexFromPoint(point) >= 0 && SelectedApp != null;
                addHotkeyToAppMenuItem.Visible = onApp;
                removeAppMenuItem.Visible = onApp;
                appMenuSeparator.Visible = onApp;
                if (onApp) removeAppMenuItem.Text = $"Remove {SelectedApp!.Process}";
                Theme.ApplyMenu(appMenu);
            };
            appList.ContextMenuStrip = appMenu;

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                AutoSize = true,
                Padding = new Padding(0, 6, 0, 0),
            };

            var addAppButton = new Button { Text = "Add app...", AutoSize = true };
            addAppButton.Click += (_, _) => AddApp();

            removeAppButton.Text = "Remove";
            removeAppButton.AutoSize = true;
            removeAppButton.Click += (_, _) => RemoveApp();

            buttons.Controls.Add(addAppButton);
            buttons.Controls.Add(removeAppButton);

            var hint = new Label
            {
                Text = "Hotkeys only work while one of these apps is in front.",
                Dock = DockStyle.Top,
                AutoSize = false,
                Height = 36,
                ForeColor = SystemColors.GrayText,
            };

            group.Controls.Add(appList);
            group.Controls.Add(hint);
            group.Controls.Add(buttons);
            return group;
        }

        GroupBox BuildHotkeysGroup()
        {
            hotkeyGroup.Text = "Hotkeys";
            hotkeyGroup.Dock = DockStyle.Fill;
            hotkeyGroup.Padding = new Padding(8);

            grid.Dock = DockStyle.Fill;
            grid.AutoGenerateColumns = false;
            grid.AllowUserToAddRows = false;
            grid.AllowUserToResizeRows = false;
            grid.RowHeadersVisible = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.MultiSelect = true;
            grid.BackgroundColor = SystemColors.Window;
            grid.BorderStyle = BorderStyle.FixedSingle;
            grid.EditMode = DataGridViewEditMode.EditOnEnter;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;

            // Unbound: its ✕ is drawn in CellFormatting, and a click removes the row
            removeColumn.HeaderText = "";
            removeColumn.ReadOnly = true;
            removeColumn.Resizable = DataGridViewTriState.False;
            removeColumn.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
            removeColumn.Width = 28;
            removeColumn.SortMode = DataGridViewColumnSortMode.NotSortable;
            removeColumn.ToolTipText = "Remove this hotkey";
            removeColumn.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            grid.Columns.Add(removeColumn);

            grid.Columns.Add(new DataGridViewComboBoxColumn
            {
                HeaderText = "Key",
                DataPropertyName = nameof(HotkeyRow.Key),
                DataSource = keyChoices,
                ValueMember = nameof(KeyChoice.Name),
                DisplayMember = nameof(KeyChoice.Label),
                FlatStyle = FlatStyle.Flat,
                FillWeight = 160,
            });
            grid.Columns.Add(CheckColumn("Needs Shift", nameof(HotkeyRow.Shift)));
            grid.Columns.Add(CheckColumn("Needs Ctrl", nameof(HotkeyRow.Ctrl)));
            grid.Columns.Add(CheckColumn("Needs Alt", nameof(HotkeyRow.Alt)));

            // Commit a checkbox as soon as it is clicked, not when focus leaves the cell
            grid.CurrentCellDirtyStateChanged += (_, _) =>
            {
                if (grid.IsCurrentCellDirty) grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            grid.DataError += (_, e) => e.ThrowException = false;
            grid.SelectionChanged += (_, _) => UpdateButtons();
            grid.KeyDown += (_, e) =>
            {
                if (e.KeyCode == System.Windows.Forms.Keys.Delete && !grid.IsCurrentCellInEditMode)
                {
                    RemoveHotkeys();
                    e.Handled = true;
                }
            };

            grid.CellFormatting += (_, e) =>
            {
                if (e.ColumnIndex != removeColumn.Index || e.RowIndex < 0 || e.CellStyle is null) return;
                e.Value = "✕";
                bool hovered = e.RowIndex == hoveredRemoveRow;
                e.CellStyle.ForeColor = hovered ? RemoveHoverColor : Theme.Muted;
                e.CellStyle.SelectionForeColor = hovered ? RemoveHoverColor : grid.DefaultCellStyle.SelectionForeColor;
                e.FormattingApplied = true;
            };
            grid.CellMouseEnter += (_, e) =>
            {
                if (e.ColumnIndex != removeColumn.Index || e.RowIndex < 0) return;
                hoveredRemoveRow = e.RowIndex;
                grid.Cursor = Cursors.Hand;
                grid.InvalidateCell(e.ColumnIndex, e.RowIndex);
            };
            grid.CellMouseLeave += (_, e) =>
            {
                if (e.ColumnIndex != removeColumn.Index || e.RowIndex < 0) return;
                hoveredRemoveRow = -1;
                grid.Cursor = Cursors.Default;
                grid.InvalidateCell(e.ColumnIndex, e.RowIndex);
            };
            grid.CellMouseClick += (_, e) =>
            {
                if (e.Button != MouseButtons.Left || e.ColumnIndex != removeColumn.Index || e.RowIndex < 0) return;
                if (grid.Rows[e.RowIndex].DataBoundItem is not HotkeyRow row) return;
                // Deferred: removing a row while the grid is still handling the
                // click on it is a reentrant call the grid refuses
                BeginInvoke(() => RemoveHotkeyRows(new[] { row }));
            };

            // Right-click a row to remove it. A row outside the selection becomes the
            // selection first, so the menu always acts on what is highlighted.
            grid.CellMouseDown += (_, e) =>
            {
                if (e.Button != MouseButtons.Right || e.RowIndex < 0) return;
                if (!grid.Rows[e.RowIndex].Selected)
                {
                    grid.EndEdit();
                    grid.ClearSelection();
                    grid.Rows[e.RowIndex].Selected = true;
                }
            };

            var addHotkeyMenuItem = new ToolStripMenuItem("Add hotkey...", null, (_, _) => AddHotkey());
            removeHotkeyMenuItem.Click += (_, _) => RemoveHotkeys();
            removeHotkeyMenuItem.ShortcutKeyDisplayString = "Del";
            hotkeyMenu.Items.Add(removeHotkeyMenuItem);
            hotkeyMenu.Items.Add(new ToolStripSeparator());
            hotkeyMenu.Items.Add(addHotkeyMenuItem);
            hotkeyMenu.Opening += (_, e) =>
            {
                if (SelectedApp == null) { e.Cancel = true; return; }

                // Right-clicking empty space below the rows offers only Add
                var hit = grid.HitTest(grid.PointToClient(Cursor.Position).X, grid.PointToClient(Cursor.Position).Y);
                if (hit.RowIndex < 0) grid.ClearSelection();

                int count = grid.SelectedRows.Count;
                removeHotkeyMenuItem.Text = count > 1 ? $"Remove {count} hotkeys" : "Remove hotkey";
                removeHotkeyMenuItem.Visible = count > 0;
                hotkeyMenu.Items[1].Visible = count > 0;
                Theme.ApplyMenu(hotkeyMenu);
            };
            grid.ContextMenuStrip = hotkeyMenu;

            hotkeyHint.Text = "Hold a key for a moment and it repeats until you let go. A ticked Shift, Ctrl or Alt means the key only rapid-fires while that is held too.";
            hotkeyHint.Dock = DockStyle.Top;
            hotkeyHint.AutoSize = false;
            hotkeyHint.Height = 36;
            hotkeyHint.ForeColor = SystemColors.GrayText;

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                AutoSize = true,
                Padding = new Padding(0, 6, 0, 0),
            };

            addHotkeyButton.Text = "Add hotkey...";
            addHotkeyButton.AutoSize = true;
            addHotkeyButton.Click += (_, _) => AddHotkey();

            removeHotkeyButton.Text = "Remove";
            removeHotkeyButton.AutoSize = true;
            removeHotkeyButton.Click += (_, _) => RemoveHotkeys();

            buttons.Controls.Add(addHotkeyButton);
            buttons.Controls.Add(removeHotkeyButton);

            hotkeyGroup.Controls.Add(grid);
            hotkeyGroup.Controls.Add(hotkeyHint);
            hotkeyGroup.Controls.Add(buttons);
            return hotkeyGroup;
        }

        static DataGridViewCheckBoxColumn CheckColumn(string header, string property) => new()
        {
            HeaderText = header,
            DataPropertyName = property,
            FillWeight = 70,
        };

        GroupBox BuildGeneralGroup()
        {
            var group = new ThemedGroupBox
            {
                Text = "General",
                Dock = DockStyle.Fill,
                AutoSize = true,
                Padding = new Padding(8, 4, 8, 8),
            };

            var rows = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
            };

            var themeRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            var themeLabel = new Label { Text = "Theme:", AutoSize = true, Margin = new Padding(3, 7, 6, 3) };

            themeBox.DropDownStyle = ComboBoxStyle.DropDownList;
            themeBox.Items.AddRange(new object[] { "Match Windows", "Light", "Dark" });
            themeBox.SelectedIndex = (int)preferences.Theme;
            themeBox.Width = 140;
            // Previewed as soon as it is picked; Cancel puts the saved theme back
            themeBox.SelectedIndexChanged += (_, _) => Theme.Mode = (ThemeMode)themeBox.SelectedIndex;

            themeRow.Controls.Add(themeLabel);
            themeRow.Controls.Add(themeBox);

            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };

            autoUpdateCheck.Text = "Check for updates automatically (once a day)";
            autoUpdateCheck.AutoSize = true;
            autoUpdateCheck.Checked = preferences.CheckForUpdatesAutomatically;
            autoUpdateCheck.Margin = new Padding(3, 7, 12, 3);
            autoUpdateCheck.Enabled = Updates.UpdateService.IsAvailable;

            var checkNow = new Button { Text = "Check now", AutoSize = true };
            checkNow.Click += (_, _) => checkForUpdates(this);

            var version = new Label
            {
                Text = $"You are running v{Updates.UpdateService.CurrentVersion}",
                AutoSize = true,
                ForeColor = SystemColors.GrayText,
                Margin = new Padding(12, 8, 3, 3),
            };

            row.Controls.Add(autoUpdateCheck);
            row.Controls.Add(checkNow);
            row.Controls.Add(version);
            rows.Controls.Add(themeRow);
            rows.Controls.Add(row);
            group.Controls.Add(rows);
            return group;
        }

        Control BuildFooter()
        {
            var footer = new TableLayoutPanel
            {
                Dock = DockStyle.Bottom,
                AutoSize = true,
                ColumnCount = 3,
                Padding = new Padding(10, 8, 10, 10),
            };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            var left = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };

            var defaultsButton = new Button { Text = "Restore defaults", AutoSize = true };
            defaultsButton.Click += (_, _) => RestoreDefaults();
            left.Controls.Add(defaultsButton);

            var importButton = new Button { Text = "Import...", AutoSize = true };
            importButton.Click += (_, _) => Import();
            left.Controls.Add(importButton);

            var exportButton = new Button { Text = "Export...", AutoSize = true };
            exportButton.Click += (_, _) => Export();
            left.Controls.Add(exportButton);

            undoButton.Text = "Undo";
            undoButton.AutoSize = true;
            undoButton.Enabled = false;
            undoButton.Click += (_, _) => Undo();
            left.Controls.Add(undoButton);

            // Only in builds published with a sponsor link; see SponsorLink
            if (openSponsor != null)
            {
                var sponsorButton = new Button
                {
                    Text = "♥ Support RapidFireKeys",
                    AutoSize = true,
                    ForeColor = Color.FromArgb(191, 38, 76),
                };
                sponsorButton.Click += (_, _) => openSponsor(this);
                left.Controls.Add(sponsorButton);
            }

            var right = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };

            var saveButton = new Button { Text = "Save", AutoSize = true, MinimumSize = new Size(80, 0) };
            saveButton.Click += (_, _) => Save();

            // Closed explicitly: this window is not modal, and a button's
            // DialogResult only closes a window opened with ShowDialog
            var cancelButton = new Button { Text = "Cancel", AutoSize = true, MinimumSize = new Size(80, 0) };
            cancelButton.Click += (_, _) => Close();

            right.Controls.Add(saveButton);
            right.Controls.Add(cancelButton);

            AcceptButton = saveButton;
            CancelButton = cancelButton;

            footer.Controls.Add(left, 0, 0);
            footer.Controls.Add(right, 2, 0);
            return footer;
        }

        void LoadCurrentConfig()
        {
            if (preferences.LoadError is { } error)
            {
                warningLabel.Text = $"Your saved settings could not be read ({error}). The defaults are shown; Save replaces them.";
                warningLabel.Visible = true;
            }
            Populate(preferences.Hotkeys);
        }

        void Populate(Dictionary<string, List<KeyBinding>> bindings)
        {
            // The rows being replaced are gone for good, so nothing is left to undo
            undoStack.Clear();
            UpdateUndoButton();

            apps.RaiseListChangedEvents = false;
            apps.Clear();

            foreach (var (process, list) in bindings)
            {
                var entry = new AppEntry { Process = process };
                foreach (var bind in list)
                {
                    var row = new HotkeyRow
                    {
                        Key = HotkeyConfig.TryParseKey(bind.Key, out Keys key) ? key.ToString() : bind.Key,
                    };
                    foreach (var mod in bind.Modifiers ?? new())
                    {
                        HotkeyConfig.TryParseKey(mod, out Keys modKey);
                        switch (modKey)
                        {
                            case Keys.Shift: row.Shift = true; break;
                            case Keys.Ctrl: row.Ctrl = true; break;
                            case Keys.Alt: row.Alt = true; break;
                            default: row.Extra.Add(mod); break;
                        }
                    }
                    entry.Hotkeys.Add(row);
                }
                apps.Add(entry);
            }

            apps.RaiseListChangedEvents = true;
            apps.ResetBindings();
            appList.SelectedIndex = appList.Items.Count > 0 ? 0 : -1;
            ShowSelectedApp();
        }

        AppEntry? SelectedApp => appList.SelectedItem as AppEntry;

        void ShowSelectedApp()
        {
            grid.EndEdit();
            var app = SelectedApp;
            grid.DataSource = app?.Hotkeys;
            hotkeyGroup.Text = app != null ? $"Hotkeys for {app.Process}" : "Hotkeys";
            UpdateButtons();
        }

        void UpdateButtons()
        {
            bool hasApp = SelectedApp != null;
            removeAppButton.Enabled = hasApp;
            addHotkeyButton.Enabled = hasApp;
            grid.Enabled = hasApp;
            removeHotkeyButton.Enabled = hasApp && grid.SelectedRows.Count > 0;
        }

        void AddApp()
        {
            using var dialog = new AddAppForm(apps.Select(a => a.Process));
            if (dialog.ShowDialog(this) != DialogResult.OK) return;

            var entry = new AppEntry { Process = dialog.ProcessName };
            apps.Add(entry);
            appList.SelectedItem = entry;
            ShowSelectedApp();

            // An app with no hotkeys does nothing, so go straight to adding one
            AddHotkey();
        }

        void RemoveApp()
        {
            if (SelectedApp is not { } app) return;

            if (app.Hotkeys.Count > 0 && MessageBox.Show(this,
                    $"Stop rapid-firing in {app.Process} and remove its {app.Hotkeys.Count} hotkey(s)?",
                    "Remove app", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            int index = apps.IndexOf(app);
            apps.Remove(app);
            PushUndo(new AppRemoval(app, index, $"Undo remove {app.Process}"));
            ShowSelectedApp();
        }

        void AddHotkey()
        {
            if (SelectedApp is not { } app) return;

            using var dialog = new CaptureKeyForm(app.Process);
            if (dialog.ShowDialog(this) != DialogResult.OK || dialog.CapturedKey is not { } key) return;

            string name = key.ToString();
            int existing = IndexOfKey(app, name);
            if (existing >= 0)
            {
                SelectRow(existing);
                MessageBox.Show(this, $"{Describe(key)} is already a hotkey for {app.Process}.",
                    "Add hotkey", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            app.Hotkeys.Add(new HotkeyRow
            {
                Key = name,
                Shift = dialog.Shift && key != Keys.Shift,
                Ctrl = dialog.Ctrl && key != Keys.Ctrl,
                Alt = dialog.Alt && key != Keys.Alt,
            });
            SelectRow(app.Hotkeys.Count - 1);
        }

        static int IndexOfKey(AppEntry app, string name)
        {
            for (int i = 0; i < app.Hotkeys.Count; i++)
            {
                if (string.Equals(app.Hotkeys[i].Key, name, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        void SelectRow(int index)
        {
            grid.ClearSelection();
            if (index < 0 || index >= grid.Rows.Count) return;
            grid.Rows[index].Selected = true;
            grid.FirstDisplayedScrollingRowIndex = index;
        }

        void RemoveHotkeys() => RemoveHotkeyRows(grid.SelectedRows.Cast<DataGridViewRow>()
            .Select(r => r.DataBoundItem)
            .OfType<HotkeyRow>()
            .ToList());

        void RemoveHotkeyRows(IReadOnlyCollection<HotkeyRow> rows)
        {
            if (SelectedApp is not { } app || rows.Count == 0) return;

            grid.EndEdit();
            var removed = rows
                .Select(row => (Index: app.Hotkeys.IndexOf(row), Row: row))
                .Where(r => r.Index >= 0)
                .OrderBy(r => r.Index)
                .ToList();
            // Highest index first, so the indexes still to remove stay valid
            for (int i = removed.Count - 1; i >= 0; i--)
                app.Hotkeys.RemoveAt(removed[i].Index);

            if (removed.Count > 0)
            {
                string what = removed.Count == 1 ? KeyLabel(removed[0].Row.Key) : $"{removed.Count} hotkeys";
                PushUndo(new HotkeysRemoval(app, removed, $"Undo remove {what}"));
            }
            hoveredRemoveRow = -1;
            grid.Cursor = Cursors.Default;
            UpdateButtons();
        }

        static string KeyLabel(string name) => HotkeyConfig.TryParseKey(name, out Keys k) ? Describe(k) : name;

        void PushUndo(Removal removal)
        {
            undoStack.Push(removal);
            UpdateUndoButton();
        }

        void UpdateUndoButton()
        {
            // The button stays a short "Undo" so the footer never reflows; the
            // tooltip says what it will bring back
            undoButton.Enabled = undoStack.Count > 0;
            undoToolTip.SetToolTip(undoButton, undoStack.TryPeek(out var next) ? $"{next.Description} (Ctrl+Z)" : null);
        }

        void Undo()
        {
            if (!undoStack.TryPop(out var removal)) return;
            grid.EndEdit();

            switch (removal)
            {
                case AppRemoval r:
                    apps.Insert(Math.Min(r.Index, apps.Count), r.App);
                    appList.SelectedItem = r.App;
                    ShowSelectedApp();
                    break;

                case HotkeysRemoval r:
                    // Lowest index first puts each row back exactly where it was
                    foreach (var (index, row) in r.Rows)
                        r.App.Hotkeys.Insert(Math.Min(index, r.App.Hotkeys.Count), row);
                    if (apps.Contains(r.App))
                    {
                        appList.SelectedItem = r.App;
                        ShowSelectedApp();
                        grid.ClearSelection();
                        foreach (var (_, row) in r.Rows)
                        {
                            int at = r.App.Hotkeys.IndexOf(row);
                            if (at >= 0 && at < grid.Rows.Count) grid.Rows[at].Selected = true;
                        }
                    }
                    break;
            }
            UpdateUndoButton();
        }

        // Ctrl+Z anywhere in the window, except while a cell is being edited,
        // where it keeps its usual meaning
        protected override bool ProcessCmdKey(ref Message msg, System.Windows.Forms.Keys keyData)
        {
            if (keyData == (System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Z)
                && !grid.IsCurrentCellInEditMode && undoStack.Count > 0)
            {
                Undo();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void RestoreDefaults()
        {
            if (MessageBox.Show(this,
                    "Replace every app and hotkey with the defaults (Diablo II: Resurrected with its usual skill keys)?\n\nNothing is saved until you press Save.",
                    "Restore defaults", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            Populate(HotkeyConfig.Defaults());
        }

        // Rebuilds the saved form of what is on screen, or explains why it can't
        Dictionary<string, List<KeyBinding>>? Collect(string action = "Save")
        {
            grid.EndEdit();
            var result = new Dictionary<string, List<KeyBinding>>();

            foreach (var app in apps)
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var list = new List<KeyBinding>();

                foreach (var row in app.Hotkeys)
                {
                    // Two rows for one key would start two repeats for a single held key
                    if (!seen.Add(row.Key))
                    {
                        appList.SelectedItem = app;
                        SelectRow(app.Hotkeys.IndexOf(row));
                        MessageBox.Show(this, $"{(HotkeyConfig.TryParseKey(row.Key, out Keys k) ? Describe(k) : row.Key)} is listed twice for {app.Process}. Remove one first.",
                            action, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return null;
                    }

                    var modifiers = new List<string>();
                    if (row.Shift) modifiers.Add(nameof(Keys.Shift));
                    if (row.Ctrl) modifiers.Add(nameof(Keys.Ctrl));
                    if (row.Alt) modifiers.Add(nameof(Keys.Alt));
                    modifiers.AddRange(row.Extra);

                    list.Add(new KeyBinding { Key = row.Key, Modifiers = modifiers.Count > 0 ? modifiers : null });
                }

                result[app.Process] = list;
            }

            return result;
        }

        void Save()
        {
            var bindings = Collect();
            if (bindings == null) return;

            preferences.Hotkeys = bindings;
            preferences.CheckForUpdatesAutomatically = autoUpdateCheck.Checked;
            preferences.Theme = (ThemeMode)themeBox.SelectedIndex;
            if (preferences.Save() is { } error)
            {
                MessageBox.Show(this, $"Your settings could not be saved: {error}",
                    "Save", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            saved = true;

            applyBindings(bindings);
            DialogResult = DialogResult.OK;
            Close();
        }

        static string FileFilter => "RapidFireKeys settings (*.json)|*.json|All files (*.*)|*.*";

        // Writes what is on screen, saved or not, so a setup can be backed up or
        // moved to another PC
        void Export()
        {
            var bindings = Collect("Export");
            if (bindings == null) return;

            using var dialog = new SaveFileDialog
            {
                Title = "Export RapidFireKeys settings",
                Filter = FileFilter,
                FileName = "RapidFireKeys settings.json",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;

            try
            {
                File.WriteAllText(dialog.FileName,
                    Preferences.Export(bindings, (ThemeMode)themeBox.SelectedIndex, autoUpdateCheck.Checked));
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"The settings could not be exported: {ex.Message}",
                    "Export", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // Loads an exported file, or a CONFIG.json from before 1.1.0, into the
        // window. Like every other change here, it is kept only if Save is pressed.
        void Import()
        {
            using var dialog = new OpenFileDialog
            {
                Title = "Import RapidFireKeys settings",
                Filter = FileFilter,
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;

            Preferences imported;
            bool hasPreferences;
            try
            {
                (imported, hasPreferences) = Preferences.Import(File.ReadAllText(dialog.FileName));
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"{Path.GetFileName(dialog.FileName)} could not be imported: {ex.Message}",
                    "Import", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            Populate(imported.Hotkeys);
            if (hasPreferences)
            {
                themeBox.SelectedIndex = (int)imported.Theme;
                autoUpdateCheck.Checked = imported.CheckForUpdatesAutomatically;
            }
            warningLabel.Visible = false;

            int hotkeyCount = imported.Hotkeys.Values.Sum(list => list.Count);
            MessageBox.Show(this,
                $"Imported {imported.Hotkeys.Count} app(s) with {hotkeyCount} hotkey(s). Press Save to keep them, or Cancel to discard.",
                "Import", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
