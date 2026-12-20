using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using QueryCopilot.Infrastructure;
using QueryCopilot.Llm;
using QueryCopilot.Models;
using QueryCopilot.Services;

namespace QueryCopilot
{
    /// <summary>
    /// Modal dialog for configuring LLM provider, credentials, and privacy/query limits.
    /// </summary>
    public sealed class SettingsDialog : Form
    {
        private readonly AiSettings _workingCopy;
        private bool _isInitializing;
        private CancellationTokenSource _testCts;

        private Panel _schemaNoticePanel;
        private ComboBox _providerCombo;
        private TextBox _baseUrlBox;
        private Label _baseUrlHintLabel;
        private TextBox _modelBox;
        private TextBox _apiKeyBox;
        private CheckBox _showKeyCheck;
        private NumericUpDown _maxTokensNumeric;
        private ComboBox _resultSharingCombo;
        private Label _allRowsWarningLabel;
        private NumericUpDown _maxRowsToSendNumeric;
        private NumericUpDown _maxRowsFetchedNumeric;
        private NumericUpDown _schemaTableCountNumeric;
        private TextBox _businessContextBox;
        private TextBox _customRolePromptBox;
        private Button _resetRolePromptButton;
        private Button _testButton;
        private Label _testStatusLabel;
        private Button _saveButton;
        private Button _cancelButton;

        public AiSettings ResultSettings { get; private set; }

        public SettingsDialog(AiSettings currentSettings)
        {
            _workingCopy = (currentSettings ?? new AiSettings()).Clone();
            InitializeUi();
            LoadSettingsIntoControls();
        }

        private void InitializeUi()
        {
            Text = "Query Copilot Settings";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(12);

            var root = new TableLayoutPanel
            {
                ColumnCount = 1,
                RowCount = 3,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill
            };

            _schemaNoticePanel = new Panel
            {
                BackColor = Color.FromArgb(255, 248, 220),
                BorderStyle = BorderStyle.FixedSingle,
                Padding = new Padding(8),
                Margin = new Padding(0, 0, 0, 10),
                AutoSize = true,
                MaximumSize = new Size(520, 0),
                Visible = !_workingCopy.HasSeenSchemaNotice
            };
            var noticeLabel = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(500, 0),
                ForeColor = Color.FromArgb(102, 77, 3),
                Text = "Privacy notice: Dataverse schema metadata (relevant table and column names) is always sent to the configured model so it can generate FetchXML. Record data is only sent if you click Explain and configure Result Sharing above SchemaOnly."
            };
            _schemaNoticePanel.Controls.Add(noticeLabel);

            var grid = new TableLayoutPanel
            {
                ColumnCount = 2,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = new Padding(0)
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 165));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 355));

            int row = 0;

            _providerCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 345 };
            _providerCombo.Items.AddRange(new object[]
            {
                AiSettings.ProviderAnthropic,
                AiSettings.ProviderOpenAiCompatible
            });
            _providerCombo.SelectedIndexChanged += OnProviderChanged;
            AddRow(grid, ref row, "Provider", _providerCombo);

            _baseUrlBox = new TextBox { Width = 345 };
            AddRow(grid, ref row, "Base URL", _baseUrlBox);

            _baseUrlHintLabel = new Label
            {
                AutoSize = true,
                ForeColor = SystemColors.GrayText,
                Margin = new Padding(3, 0, 3, 6)
            };
            AddRow(grid, ref row, string.Empty, _baseUrlHintLabel);

            _modelBox = new TextBox { Width = 345 };
            AddRow(grid, ref row, "Model ID", _modelBox);

            var keyPanel = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                AutoSize = true,
                WrapContents = false,
                Margin = new Padding(0)
            };
            _apiKeyBox = new TextBox { Width = 275, UseSystemPasswordChar = true };
            _showKeyCheck = new CheckBox { Text = "Show", AutoSize = true, Margin = new Padding(6, 4, 0, 0) };
            _showKeyCheck.CheckedChanged += (s, e) => _apiKeyBox.UseSystemPasswordChar = !_showKeyCheck.Checked;
            keyPanel.Controls.Add(_apiKeyBox);
            keyPanel.Controls.Add(_showKeyCheck);
            AddRow(grid, ref row, "API Key", keyPanel);

            _maxTokensNumeric = CreateNumeric(128, 128000, 2048);
            AddRow(grid, ref row, "Max tokens", _maxTokensNumeric);

            _resultSharingCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 345 };
            _resultSharingCombo.Items.AddRange(new object[]
            {
                ResultSharing.SchemaOnly,
                ResultSharing.SampleRows,
                ResultSharing.AllRows
            });
            _resultSharingCombo.SelectedIndexChanged += (s, e) => UpdateAllRowsWarning();
            AddRow(grid, ref row, "Result sharing (Explain)", _resultSharingCombo);

            _allRowsWarningLabel = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(345, 0),
                ForeColor = Color.Firebrick,
                Text = "Warning: AllRows sends all fetched Dataverse record data to the configured LLM.",
                Margin = new Padding(3, 0, 3, 6),
                Visible = false
            };
            AddRow(grid, ref row, string.Empty, _allRowsWarningLabel);

            _maxRowsToSendNumeric = CreateNumeric(1, 5000, 20);
            AddRow(grid, ref row, "Max sample rows to send", _maxRowsToSendNumeric);

            _maxRowsFetchedNumeric = CreateNumeric(1, 50000, 5000);
            AddRow(grid, ref row, "Max rows fetched", _maxRowsFetchedNumeric);

            _schemaTableCountNumeric = CreateNumeric(1, 50, 8);
            AddRow(grid, ref row, "Schema table count", _schemaTableCountNumeric);

            _businessContextBox = new TextBox
            {
                Width = 345,
                Height = 75,
                Multiline = true,
                ScrollBars = ScrollBars.Vertical
            };
            AddRow(grid, ref row, "Business context (optional)", _businessContextBox);

            _customRolePromptBox = new TextBox
            {
                Width = 345,
                Height = 190,
                Multiline = true,
                ScrollBars = ScrollBars.Vertical,
                WordWrap = true
            };
            AddRow(grid, ref row, "Custom role prompt (advanced)", _customRolePromptBox);

            _resetRolePromptButton = new Button { Text = "Reset to default", AutoSize = true };
            _resetRolePromptButton.Click += (s, e) => _customRolePromptBox.Text = DefaultPrompts.DefaultRolePrompt;
            AddRow(grid, ref row, string.Empty, _resetRolePromptButton);

            _testButton = new Button { Text = "Test connection", AutoSize = true, Padding = new Padding(8, 3, 8, 3) };
            _testButton.Click += OnTestConnectionClick;
            AddRow(grid, ref row, string.Empty, _testButton);

            _testStatusLabel = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(345, 0),
                Margin = new Padding(3, 4, 3, 8),
                Text = string.Empty
            };
            AddRow(grid, ref row, string.Empty, _testStatusLabel);

            var buttonBar = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                Dock = DockStyle.Fill,
                AutoSize = true,
                Padding = new Padding(0, 8, 0, 0)
            };
            _cancelButton = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 85, Height = 28 };
            _saveButton = new Button { Text = "Save", Width = 85, Height = 28 };
            _saveButton.Click += OnSaveClick;

            buttonBar.Controls.Add(_cancelButton);
            buttonBar.Controls.Add(_saveButton);

            root.Controls.Add(_schemaNoticePanel, 0, 0);
            root.Controls.Add(grid, 0, 1);
            root.Controls.Add(buttonBar, 0, 2);

            Controls.Add(root);

            AcceptButton = _saveButton;
            CancelButton = _cancelButton;
            FormClosing += OnFormClosing;
        }

        private static NumericUpDown CreateNumeric(int min, int max, int defaultValue)
        {
            return new NumericUpDown
            {
                Minimum = min,
                Maximum = max,
                Value = defaultValue,
                Width = 120
            };
        }

        private static void AddRow(TableLayoutPanel grid, ref int row, string labelText, Control control)
        {
            grid.RowCount = row + 1;
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            if (!string.IsNullOrEmpty(labelText))
            {
                var label = new Label
                {
                    Text = labelText,
                    AutoSize = true,
                    Anchor = AnchorStyles.Left,
                    Margin = new Padding(0, 6, 8, 6)
                };
                grid.Controls.Add(label, 0, row);
            }

            control.Margin = new Padding(3, 3, 3, 3);
            grid.Controls.Add(control, 1, row);
            row++;
        }

        private void LoadSettingsIntoControls()
        {
            _isInitializing = true;
            try
            {
                string provider = string.Equals(_workingCopy.Provider, AiSettings.ProviderOpenAiCompatible, StringComparison.OrdinalIgnoreCase)
                    ? AiSettings.ProviderOpenAiCompatible
                    : AiSettings.ProviderAnthropic;

                _providerCombo.SelectedItem = provider;
                _baseUrlBox.Text = string.IsNullOrWhiteSpace(_workingCopy.BaseUrl)
                    ? AiSettings.GetDefaultBaseUrl(provider)
                    : _workingCopy.BaseUrl;
                _modelBox.Text = _workingCopy.Model ?? string.Empty;

                try
                {
                    _apiKeyBox.Text = SecretProtector.Unprotect(_workingCopy.ProtectedApiKey);
                }
                catch (InvalidOperationException ex)
                {
                    _apiKeyBox.Text = string.Empty;
                    _testStatusLabel.ForeColor = Color.Firebrick;
                    _testStatusLabel.Text = ex.Message;
                }

                _maxTokensNumeric.Value = Clamp(_workingCopy.MaxTokens, _maxTokensNumeric);
                _resultSharingCombo.SelectedItem = _workingCopy.ResultSharing;
                _maxRowsToSendNumeric.Value = Clamp(_workingCopy.MaxRowsToSend, _maxRowsToSendNumeric);
                _maxRowsFetchedNumeric.Value = Clamp(_workingCopy.MaxRowsFetched, _maxRowsFetchedNumeric);
                _schemaTableCountNumeric.Value = Clamp(_workingCopy.SchemaTableCount, _schemaTableCountNumeric);
                _businessContextBox.Text = _workingCopy.BusinessContext ?? string.Empty;
                _customRolePromptBox.Text = _workingCopy.CustomRolePrompt ?? DefaultPrompts.DefaultRolePrompt;

                UpdateProviderHint();
                UpdateAllRowsWarning();
            }
            finally
            {
                _isInitializing = false;
            }
        }

        private static decimal Clamp(int value, NumericUpDown numeric)
        {
            if (value < numeric.Minimum) return numeric.Minimum;
            if (value > numeric.Maximum) return numeric.Maximum;
            return value;
        }

        private void OnProviderChanged(object sender, EventArgs e)
        {
            UpdateProviderHint();
            if (_isInitializing)
            {
                return;
            }

            string selected = _providerCombo.SelectedItem as string;
            _baseUrlBox.Text = AiSettings.GetDefaultBaseUrl(selected);
        }

        private void UpdateProviderHint()
        {
            string selected = _providerCombo.SelectedItem as string;
            if (string.Equals(selected, AiSettings.ProviderOpenAiCompatible, StringComparison.OrdinalIgnoreCase))
            {
                _baseUrlHintLabel.Text = "e.g. https://api.openai.com/v1 or http://localhost:11434/v1 (API key optional for local models)";
            }
            else
            {
                _baseUrlHintLabel.Text = "e.g. https://api.anthropic.com (API key required)";
            }
        }

        private void UpdateAllRowsWarning()
        {
            bool isAllRows = _resultSharingCombo.SelectedItem is ResultSharing rs && rs == ResultSharing.AllRows;
            _allRowsWarningLabel.Visible = isAllRows;
        }

        private AiSettings BuildSettingsFromControls()
        {
            string provider = _providerCombo.SelectedItem as string ?? AiSettings.ProviderAnthropic;
            string baseUrl = string.IsNullOrWhiteSpace(_baseUrlBox.Text)
                ? AiSettings.GetDefaultBaseUrl(provider)
                : _baseUrlBox.Text.Trim();

            return new AiSettings
            {
                Provider = provider,
                BaseUrl = baseUrl,
                Model = _modelBox.Text.Trim(),
                ProtectedApiKey = SecretProtector.Protect(_apiKeyBox.Text),
                MaxTokens = (int)_maxTokensNumeric.Value,
                ResultSharing = _resultSharingCombo.SelectedItem is ResultSharing rs ? rs : ResultSharing.SchemaOnly,
                MaxRowsToSend = (int)_maxRowsToSendNumeric.Value,
                MaxRowsFetched = (int)_maxRowsFetchedNumeric.Value,
                SchemaTableCount = (int)_schemaTableCountNumeric.Value,
                HasSeenSchemaNotice = true,
                BusinessContext = _businessContextBox.Text,
                CustomRolePrompt = _customRolePromptBox.Text
            };
        }

        private async void OnTestConnectionClick(object sender, EventArgs e)
        {
            _testCts?.Cancel();
            _testCts?.Dispose();
            _testCts = new CancellationTokenSource();
            CancellationToken ct = _testCts.Token;

            _testButton.Enabled = false;
            _saveButton.Enabled = false;
            _testStatusLabel.ForeColor = SystemColors.ControlText;
            _testStatusLabel.Text = "Testing connection...";

            try
            {
                AiSettings candidate = BuildSettingsFromControls();
                ILlmProvider provider = LlmFactory.Create(candidate);
                string reply = await provider.CompleteAsync(
                    "You are a connection test. Reply briefly.",
                    new[] { new ChatTurn("user", "Reply with OK.") },
                    ct);

                string preview = reply.Trim().Replace("\r", " ").Replace("\n", " ");
                if (preview.Length > 100)
                {
                    preview = preview.Substring(0, 100) + "...";
                }

                _testStatusLabel.ForeColor = Color.DarkGreen;
                _testStatusLabel.Text = $"Connection succeeded. Model replied: {preview}";
            }
            catch (OperationCanceledException)
            {
                _testStatusLabel.ForeColor = SystemColors.GrayText;
                _testStatusLabel.Text = "Connection test cancelled.";
            }
            catch (LlmException ex)
            {
                _testStatusLabel.ForeColor = Color.Firebrick;
                _testStatusLabel.Text = ex.Message;
            }
            catch (Exception ex)
            {
                _testStatusLabel.ForeColor = Color.Firebrick;
                _testStatusLabel.Text = $"Test failed: {ex.Message}";
            }
            finally
            {
                if (!IsDisposed)
                {
                    _testButton.Enabled = true;
                    _saveButton.Enabled = true;
                }
            }
        }

        private void OnSaveClick(object sender, EventArgs e)
        {
            if (_customRolePromptBox.Text.IndexOf("{SCHEMA}", StringComparison.Ordinal) < 0)
            {
                MessageBox.Show(
                    this,
                    "The custom role prompt must contain the {SCHEMA} placeholder so the model can use the connected environment's schema.",
                    "Invalid custom role prompt",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                _customRolePromptBox.Focus();
                return;
            }

            ResultSettings = BuildSettingsFromControls();
            DialogResult = DialogResult.OK;
            Close();
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            _testCts?.Cancel();
            _testCts?.Dispose();
            _testCts = null;
        }
    }
}
