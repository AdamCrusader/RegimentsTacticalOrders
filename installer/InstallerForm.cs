using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RegimentsTacticalOrders.Installer
{
    public sealed class InstallerForm : Form
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private static readonly Color BgDark = Color.FromArgb(15, 20, 26);
        private static readonly Color CardBg = Color.FromArgb(24, 31, 40);
        private static readonly Color InputBg = Color.FromArgb(13, 17, 23);
        private static readonly Color BorderCol = Color.FromArgb(48, 59, 73);
        private static readonly Color TextPrimary = Color.FromArgb(230, 237, 243);
        private static readonly Color TextMuted = Color.FromArgb(139, 148, 158);
        private static readonly Color AccentBlue = Color.FromArgb(47, 129, 247);
        private static readonly Color AccentGreen = Color.FromArgb(46, 160, 67);
        private static readonly Color AccentAmber = Color.FromArgb(210, 153, 34);
        private static readonly Color ButtonSecondaryBg = Color.FromArgb(38, 46, 58);
        private static readonly Color ButtonDisabledBg = Color.FromArgb(24, 30, 38);
        private static readonly Color ButtonDisabledFg = Color.FromArgb(108, 118, 130);

        private sealed class DarkButton : Button
        {
            protected override void OnPaint(PaintEventArgs pevent)
            {
                if (Enabled)
                {
                    base.OnPaint(pevent);
                    return;
                }

                Rectangle rect = ClientRectangle;
                using (var bgBrush = new SolidBrush(ButtonDisabledBg))
                using (var borderPen = new Pen(BorderCol, 1f))
                {
                    pevent.Graphics.FillRectangle(bgBrush, rect);
                    pevent.Graphics.DrawRectangle(borderPen, 0, 0, Math.Max(0, rect.Width - 1), Math.Max(0, rect.Height - 1));
                }

                TextRenderer.DrawText(
                    pevent.Graphics,
                    Text,
                    Font,
                    rect,
                    ButtonDisabledFg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }
        }

        private readonly ModInstallerService _service;
        private readonly GameLocationResult _initialDetected;
        private readonly TextBox _pathBox;
        private readonly Label _validationLabel;
        private readonly Label _statusDotLabel;
        private readonly Label _statusTextLabel;
        private readonly Label _feedbackBanner;
        private readonly CheckBox _removeConfigCheck;
        private readonly Dictionary<string, CheckBox> _companionChecks = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);
        private string _lastSyncedCompanionRoot;
        private readonly Button _installButton;
        private readonly Button _uninstallButton;
        private readonly Button _browseButton;
        private readonly Button _closeButton;
        private readonly Icon _customIcon;

        private readonly Font _titleFont;
        private readonly Font _subtitleFont;
        private readonly Font _sectionFont;
        private readonly Font _bodyFont;
        private readonly Font _smallFont;
        private readonly Font _inputFont;
        private readonly Font _boldButtonFont;

        public string CurrentValidationText => _validationLabel?.Text ?? string.Empty;

        public InstallerForm() : this(null, null, null) { }

        public InstallerForm(string initialDirOverride = null, ModInstallerService service = null, GameLocationResult initialLocation = null)
        {
            _service = service ?? new ModInstallerService();

            _titleFont = new Font("Segoe UI Semibold", 13.5f, FontStyle.Bold);
            _subtitleFont = new Font("Segoe UI", 9f, FontStyle.Regular);
            _sectionFont = new Font("Segoe UI Semibold", 9f, FontStyle.Bold);
            _bodyFont = new Font("Segoe UI", 9f, FontStyle.Regular);
            _smallFont = new Font("Segoe UI", 8.5f, FontStyle.Regular);
            _inputFont = new Font("Segoe UI", 9.5f, FontStyle.Regular);
            _boldButtonFont = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold);

            Text = $"Regiments Tactical Orders Setup (v{ModInstallerService.BundledModVersion})";
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(600, 562);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = BgDark;
            ForeColor = TextPrimary;

            _customIcon = BuildTacticalAppIcon();
            if (_customIcon != null)
                Icon = _customIcon;

            // Header Panel
            var headerPanel = new Panel
            {
                Dock = DockStyle.Top,
                Size = new Size(ClientSize.Width, 74),
                BackColor = CardBg
            };

            var titleLabel = CreateLabel("REGIMENTS TACTICAL ORDERS", _titleFont, TextPrimary, new Point(22, 14));

            var versionBadge = new Label
            {
                Text = $"v{ModInstallerService.BundledModVersion} • Offline Setup",
                Font = _sectionFont,
                ForeColor = Color.FromArgb(121, 192, 255),
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleRight,
                UseMnemonic = false,
                Location = new Point(380, 17),
                Size = new Size(198, 22),
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };

            var subtitleLabel = CreateLabel(
                "3D Vector NATO Map  •  Masked Move  •  Bounding Overwatch  •  Shoot & Scoot  •  Resupply  •  Slow-Mo",
                _subtitleFont,
                TextMuted,
                new Point(23, 44));

            var headerRule = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 1,
                BackColor = BorderCol
            };

            headerPanel.Controls.Add(titleLabel);
            headerPanel.Controls.Add(versionBadge);
            headerPanel.Controls.Add(subtitleLabel);
            headerPanel.Controls.Add(headerRule);
            Controls.Add(headerPanel);

            // Folder Selection Section
            Controls.Add(CreateLabel("Regiments Game Folder:", _sectionFont, TextPrimary, new Point(22, 92)));

            _pathBox = new TextBox
            {
                Location = new Point(22, 116),
                Size = new Size(462, 27),
                Font = _inputFont,
                BackColor = InputBg,
                ForeColor = TextPrimary,
                BorderStyle = BorderStyle.FixedSingle
            };
            _pathBox.TextChanged += (_, __) => RefreshStatusView(clearFeedback: false);
            Controls.Add(_pathBox);

            _browseButton = CreateStyledButton("Browse...", new Point(492, 114), new Size(86, 28), ButtonSecondaryBg, TextPrimary, _bodyFont);
            _browseButton.Click += OnBrowseClicked;
            Controls.Add(_browseButton);

            _validationLabel = new Label
            {
                Text = "Checking installation path...",
                Font = _bodyFont,
                ForeColor = TextMuted,
                UseMnemonic = false,
                AutoSize = false,
                Location = new Point(22, 148),
                Size = new Size(556, 20)
            };
            Controls.Add(_validationLabel);

            // Status Card
            var statusCard = new Panel
            {
                Location = new Point(22, 176),
                Size = new Size(556, 98),
                BackColor = CardBg,
                BorderStyle = BorderStyle.FixedSingle
            };

            var statusCaption = CreateLabel("Current Status:", _sectionFont, TextMuted, new Point(14, 14));
            _statusDotLabel = CreateLabel("●", _sectionFont, TextMuted, new Point(126, 13));

            _statusTextLabel = new Label
            {
                Text = "Not Installed",
                Font = _sectionFont,
                ForeColor = TextPrimary,
                UseMnemonic = false,
                AutoSize = false,
                Location = new Point(144, 14),
                Size = new Size(398, 20)
            };

            var loaderCaption = CreateLabel("Bundled Loader:", _bodyFont, TextMuted, new Point(14, 42));
            var loaderValue = CreateLabel(
                $"BepInEx {ModInstallerService.BundledBepInExVersion} (win_x64) — No extra downloads required",
                _bodyFont,
                TextPrimary,
                new Point(128, 42));

            var saveNote = CreateLabel(
                "Safe Install: Your Regiments campaign & operational save files are never modified.",
                _smallFont,
                TextMuted,
                new Point(14, 69));

            statusCard.Controls.Add(statusCaption);
            statusCard.Controls.Add(_statusDotLabel);
            statusCard.Controls.Add(_statusTextLabel);
            statusCard.Controls.Add(loaderCaption);
            statusCard.Controls.Add(loaderValue);
            statusCard.Controls.Add(saveNote);
            Controls.Add(statusCard);

            // Optional Companion Mods Card (Winds of Change Suite)
            var companionsCard = new Panel
            {
                Location = new Point(22, 284),
                Size = new Size(556, 128),
                BackColor = CardBg,
                BorderStyle = BorderStyle.FixedSingle
            };
            companionsCard.Controls.Add(CreateLabel(
                "Optional Companion Mods (Winds of Change Suite — 100% Independent):",
                _sectionFont,
                TextPrimary,
                new Point(14, 10)));

            int compY = 34;
            foreach (CompanionModDescriptor comp in ModInstallerService.CompanionMods)
            {
                var cb = new CheckBox
                {
                    Text = comp.DisplayName,
                    Font = _bodyFont,
                    ForeColor = TextPrimary,
                    UseMnemonic = false,
                    AutoSize = true,
                    Location = new Point(16, compY),
                    Checked = true
                };
                _companionChecks[comp.Id] = cb;
                companionsCard.Controls.Add(cb);
                compY += 22;
            }
            Controls.Add(companionsCard);

            // Uninstall Config Checkbox
            _removeConfigCheck = new CheckBox
            {
                Text = "Also delete saved hotkeys & overlay visual settings on uninstall",
                Font = _bodyFont,
                ForeColor = TextMuted,
                UseMnemonic = false,
                AutoSize = true,
                Location = new Point(24, 424),
                Checked = false
            };
            Controls.Add(_removeConfigCheck);

            // Feedback Message Banner
            _feedbackBanner = new Label
            {
                Text = "Ready.",
                Font = _bodyFont,
                ForeColor = TextMuted,
                UseMnemonic = false,
                AutoSize = false,
                Location = new Point(22, 454),
                Size = new Size(556, 36)
            };
            Controls.Add(_feedbackBanner);

            // Action Buttons
            _installButton = CreateStyledButton("Install Mod", new Point(22, 504), new Size(210, 38), AccentGreen, Color.White, _boldButtonFont);
            _installButton.Click += OnInstallClicked;
            Controls.Add(_installButton);

            _uninstallButton = CreateStyledButton("Uninstall Mod", new Point(244, 504), new Size(160, 38), ButtonSecondaryBg, TextPrimary, _sectionFont);
            _uninstallButton.Click += OnUninstallClicked;
            Controls.Add(_uninstallButton);

            _closeButton = CreateStyledButton("Close", new Point(484, 504), new Size(94, 38), ButtonSecondaryBg, TextPrimary, _bodyFont);
            _closeButton.Click += (_, __) => Close();
            Controls.Add(_closeButton);

            CancelButton = _closeButton;

            // Populate detected path on launch
            _initialDetected = initialLocation ?? GameLocator.AutoDetect(initialDirOverride);
            if (!string.IsNullOrWhiteSpace(_initialDetected.RootPath))
                _pathBox.Text = _initialDetected.RootPath;

            RefreshStatusView(clearFeedback: true);

            Shown += (_, __) =>
            {
                _pathBox.SelectionStart = 0;
                _pathBox.SelectionLength = 0;
                ActiveControl = _installButton.Enabled ? (Control)_installButton : _browseButton;
            };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _customIcon?.Dispose();
                _titleFont?.Dispose();
                _subtitleFont?.Dispose();
                _sectionFont?.Dispose();
                _bodyFont?.Dispose();
                _smallFont?.Dispose();
                _inputFont?.Dispose();
                _boldButtonFont?.Dispose();
            }
            base.Dispose(disposing);
        }

        private List<string> GetSelectedCompanionIds()
        {
            var selected = new List<string>();
            foreach (var kvp in _companionChecks)
            {
                if (kvp.Value.Checked)
                    selected.Add(kvp.Key);
            }
            return selected;
        }

        private static Label CreateLabel(string text, Font font, Color foreColor, Point location)
        {
            return new Label
            {
                Text = text,
                Font = font,
                ForeColor = foreColor,
                UseMnemonic = false,
                AutoSize = true,
                Location = location
            };
        }

        private static Button CreateStyledButton(string text, Point location, Size size, Color backColor, Color foreColor, Font font)
        {
            var btn = new DarkButton
            {
                Text = text,
                Location = location,
                Size = size,
                BackColor = backColor,
                ForeColor = foreColor,
                Font = font,
                UseMnemonic = false,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false
            };
            btn.FlatAppearance.BorderColor = BorderCol;
            btn.FlatAppearance.BorderSize = 1;
            return btn;
        }

        private void OnBrowseClicked(object sender, EventArgs e)
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "Select Regiments.exe (or click Open inside your Regiments folder)";
                dlg.Filter = "Regiments Executable (Regiments.exe)|Regiments.exe|All Files (*.*)|*.*";
                dlg.CheckFileExists = false;
                dlg.CheckPathExists = true;
                dlg.ValidateNames = false;
                dlg.FileName = "Regiments.exe";

                string currentNormalized = GameLocator.NormalizeCandidatePath(_pathBox.Text);
                if (!string.IsNullOrWhiteSpace(currentNormalized) && Directory.Exists(currentNormalized))
                    dlg.InitialDirectory = currentNormalized;

                if (dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.FileName))
                {
                    string snapped = GameLocator.NormalizeCandidatePath(dlg.FileName);
                    _pathBox.Text = snapped;
                    RefreshStatusView(clearFeedback: true);
                }
            }
        }

        private void OnInstallClicked(object sender, EventArgs e)
        {
            string normalized = GameLocator.NormalizeCandidatePath(_pathBox.Text);
            if (!string.Equals(_pathBox.Text, normalized, StringComparison.Ordinal))
                _pathBox.Text = normalized;

            Cursor = Cursors.WaitCursor;
            OperationResult res;
            try
            {
                res = _service.InstallOrUpdate(normalized, GetSelectedCompanionIds());
            }
            finally
            {
                Cursor = Cursors.Default;
            }

            HandleOperationResult(res, normalized);
        }

        private void OnUninstallClicked(object sender, EventArgs e)
        {
            string normalized = GameLocator.NormalizeCandidatePath(_pathBox.Text);
            InstallState state = _service.InspectInstallState(normalized);
            string extraNote = state.OtherPluginFiles.Count > 0
                ? "\n\nOther BepInEx plugins were detected and will be kept intact."
                : "\n\nBepInEx mod loader files will also be removed so your game folder returns to clean vanilla.";

            DialogResult confirm = MessageBox.Show(
                this,
                "Uninstall Regiments Tactical Orders from this game folder?" + extraNote,
                "Confirm Uninstall",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);

            if (confirm != DialogResult.Yes)
                return;

            Cursor = Cursors.WaitCursor;
            OperationResult res;
            try
            {
                res = _service.Uninstall(normalized, removeModConfig: _removeConfigCheck.Checked);
            }
            finally
            {
                Cursor = Cursors.Default;
            }

            HandleOperationResult(res, normalized);
        }

        private void HandleOperationResult(OperationResult res, string targetDir)
        {
            if (res.Success)
            {
                RefreshStatusView(clearFeedback: false);
                _feedbackBanner.ForeColor = Color.FromArgb(86, 211, 100);
                _feedbackBanner.Text = "✓ " + res.Message;
                return;
            }

            if (res.RequiresElevation)
            {
                DialogResult elevate = MessageBox.Show(
                    this,
                    res.Message + "\n\nWould you like to relaunch Setup as Administrator to complete this action?",
                    "Administrator Permission Required",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);

                if (elevate == DialogResult.Yes && TryRelaunchAsAdministrator(targetDir))
                {
                    Close();
                    return;
                }
            }
            else if (res.GameIsRunning)
            {
                MessageBox.Show(this, res.Message, "Close Regiments First", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }

            RefreshStatusView(clearFeedback: false);
            _feedbackBanner.ForeColor = Color.FromArgb(248, 81, 73);
            _feedbackBanner.Text = "⚠ " + res.Message;
        }

        private static bool TryRelaunchAsAdministrator(string targetDir)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = Application.ExecutablePath,
                    Arguments = CliRunner.FormatElevatedArguments(targetDir, CliAction.LaunchGui),
                    Verb = "runas",
                    UseShellExecute = true
                };
                Process.Start(psi);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void RefreshStatusView(bool clearFeedback)
        {
            DetectionSource source = DetectionSource.ManualOrCli;
            if (_initialDetected != null && !string.IsNullOrWhiteSpace(_initialDetected.RootPath))
            {
                string currentNorm = GameLocator.NormalizeCandidatePath(_pathBox.Text);
                if (string.Equals(currentNorm, _initialDetected.RootPath, StringComparison.OrdinalIgnoreCase))
                    source = _initialDetected.Source;
            }

            GameLocationResult validation = string.IsNullOrWhiteSpace(_pathBox.Text) && _initialDetected != null && !_initialDetected.IsValid
                ? _initialDetected
                : GameLocator.ValidateGameRoot(_pathBox.Text, source);

            if (!validation.IsValid)
            {
                _validationLabel.ForeColor = string.IsNullOrWhiteSpace(_pathBox.Text) ? AccentAmber : Color.FromArgb(248, 81, 73);
                _validationLabel.Text = "⚠ " + validation.ValidationMessage;

                _statusDotLabel.ForeColor = TextMuted;
                _statusTextLabel.ForeColor = TextMuted;
                _statusTextLabel.Text = "Waiting for valid Regiments folder";

                _installButton.Enabled = false;
                _installButton.BackColor = ButtonSecondaryBg;
                _installButton.Text = "Install Mod";

                _uninstallButton.Enabled = false;
                _uninstallButton.ForeColor = TextMuted;

                if (clearFeedback)
                {
                    _feedbackBanner.ForeColor = TextMuted;
                    _feedbackBanner.Text = "Click Browse... and pick Regiments.exe if your game is installed in a custom location.";
                }
                return;
            }

            _validationLabel.ForeColor = Color.FromArgb(86, 211, 100);
            _validationLabel.Text = "✓ " + validation.ValidationMessage;

            InstallState state = _service.InspectInstallState(validation.RootPath);
            if (!string.Equals(_lastSyncedCompanionRoot, validation.RootPath, StringComparison.OrdinalIgnoreCase))
            {
                _lastSyncedCompanionRoot = validation.RootPath;
                if (state.HasMod)
                {
                    var installedSet = new HashSet<string>(state.InstalledCompanionIds, StringComparer.OrdinalIgnoreCase);
                    foreach (var kvp in _companionChecks)
                        kvp.Value.Checked = installedSet.Contains(kvp.Key);
                }
                else
                {
                    foreach (var kvp in _companionChecks)
                        kvp.Value.Checked = true;
                }
            }
            _installButton.Enabled = true;

            if (state.HasMod && state.HasBepInEx)
            {
                bool sameVersion = string.Equals(
                    state.InstalledModVersion,
                    ModInstallerService.BundledModVersion,
                    StringComparison.OrdinalIgnoreCase);

                if (sameVersion)
                {
                    _statusDotLabel.ForeColor = Color.FromArgb(86, 211, 100);
                    _statusTextLabel.ForeColor = Color.FromArgb(86, 211, 100);
                    _statusTextLabel.Text = $"Installed (v{state.InstalledModVersion}) — Ready to play";
                    _installButton.Text = "Reinstall / Repair";
                    _installButton.BackColor = AccentBlue;
                }
                else
                {
                    _statusDotLabel.ForeColor = AccentAmber;
                    _statusTextLabel.ForeColor = AccentAmber;
                    _statusTextLabel.Text = $"Installed (v{state.InstalledModVersion}) — Update v{ModInstallerService.BundledModVersion} ready";
                    _installButton.Text = $"Update to v{ModInstallerService.BundledModVersion}";
                    _installButton.BackColor = AccentGreen;
                }

                _uninstallButton.Enabled = true;
                _uninstallButton.ForeColor = Color.FromArgb(255, 161, 152);
            }
            else if (state.HasBepInEx || state.HasMod)
            {
                _statusDotLabel.ForeColor = AccentAmber;
                _statusTextLabel.ForeColor = AccentAmber;
                _statusTextLabel.Text = state.HasBepInEx
                    ? "BepInEx detected — Mod not installed yet"
                    : "Mod DLL present, but BepInEx loader missing (click Install to repair)";
                _installButton.Text = "Install Mod";
                _installButton.BackColor = AccentGreen;

                _uninstallButton.Enabled = state.HasMod;
                _uninstallButton.ForeColor = state.HasMod ? Color.FromArgb(255, 161, 152) : TextMuted;
            }
            else
            {
                _statusDotLabel.ForeColor = TextMuted;
                _statusTextLabel.ForeColor = TextPrimary;
                _statusTextLabel.Text = "Not Installed (Clean vanilla folder)";
                _installButton.Text = "Install Mod";
                _installButton.BackColor = AccentGreen;

                _uninstallButton.Enabled = false;
                _uninstallButton.ForeColor = TextMuted;
            }

            if (clearFeedback)
            {
                _feedbackBanner.ForeColor = TextMuted;
                _feedbackBanner.Text = state.HasMod
                    ? "Hotkeys: U (NATO Map) • F8 (Options) • G/J (Spot / Masked) • Y/Alt+Y (Scoot / Bound) • K (Resupply) • L (TOT) • \\ (Slow-Mo)"
                    : "Click 'Install Mod' to set up BepInEx and Regiments Tactical Orders in one step.";
            }
        }

        private static Icon BuildTacticalAppIcon()
        {
            try
            {
                using (var bmp = new Bitmap(32, 32))
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.FromArgb(18, 25, 34));

                    using (var borderPen = new Pen(Color.FromArgb(72, 149, 239), 2f))
                    using (var threatPen = new Pen(Color.FromArgb(248, 81, 73), 1.8f))
                    using (var tickPen = new Pen(Color.FromArgb(121, 192, 255), 1.5f))
                    {
                        g.DrawRectangle(borderPen, 2, 2, 27, 27);
                        g.DrawEllipse(borderPen, 6, 8, 19, 15);
                        g.DrawArc(threatPen, 4, 4, 23, 23, 200, 110);
                        g.DrawLine(tickPen, 16, 4, 16, 9);
                        g.DrawLine(tickPen, 16, 23, 16, 28);
                        g.DrawLine(tickPen, 4, 16, 9, 16);
                        g.DrawLine(tickPen, 23, 16, 28, 16);
                    }

                    IntPtr hIcon = bmp.GetHicon();
                    try
                    {
                        using (Icon wrapped = Icon.FromHandle(hIcon))
                        {
                            return (Icon)wrapped.Clone();
                        }
                    }
                    finally
                    {
                        DestroyIcon(hIcon);
                    }
                }
            }
            catch
            {
                return null;
            }
        }
    }
}
