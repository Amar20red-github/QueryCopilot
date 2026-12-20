using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using McTools.Xrm.Connection;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using QueryCopilot.Infrastructure;
using QueryCopilot.Llm;
using QueryCopilot.Models;
using QueryCopilot.Services;
using XrmToolBox.Extensibility;
using Label = System.Windows.Forms.Label;

namespace QueryCopilot
{
    /// <summary>
    /// Main XrmToolBox plugin control hosting the chat transcript, query editor, results grid, and log view.
    /// </summary>
    public class QueryCopilotControl : PluginControlBase
    {
        private readonly ToolStrip _toolbar = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden };
        private readonly ToolStripButton _settingsButton = new ToolStripButton("Settings");
        private readonly ToolStripButton _reloadMetadataButton = new ToolStripButton("Reload metadata");
        private readonly ToolStripButton _newChatToolbarButton = new ToolStripButton("New chat");
        private readonly ToolStripButton _whoAmIButton = new ToolStripButton("Test WhoAmI");

        private readonly SplitContainer _split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            SplitterWidth = 6
        };

        // Left pane: Chat transcript + prompt input
        private readonly RichTextBox _chatTranscript = new RichTextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            BackColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle,
            DetectUrls = false,
            WordWrap = true,
            Font = new Font("Segoe UI", 9.5f)
        };

        private readonly TextBox _promptInput = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            AcceptsReturn = true,
            ScrollBars = ScrollBars.Vertical,
            Font = new Font("Segoe UI", 9.5f)
        };

        private readonly Button _sendButton = new Button
        {
            Text = "Send",
            Width = 76,
            Height = 28
        };
        private readonly Button _cancelButton = new Button
        {
            Text = "Cancel",
            Width = 76,
            Height = 28,
            Enabled = false
        };
        private readonly Button _newChatButton = new Button
        {
            Text = "New chat",
            Width = 84,
            Height = 28
        };

        // Right pane: Query / Results / Log tabs
        private readonly TabControl _rightTabs = new TabControl { Dock = DockStyle.Fill };
        private TabPage _queryTab;
        private TabPage _resultsTab;
        private TabPage _logTab;

        private readonly TextBox _queryEditor = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            AcceptsTab = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            Font = new Font("Consolas", 10f)
        };
        private readonly Button _copyQueryButton = new Button
        {
            Text = "Copy",
            AutoSize = true,
            Padding = new Padding(8, 2, 8, 2),
            Enabled = false
        };
        private readonly Button _runQueryButton = new Button
        {
            Text = "Run",
            AutoSize = true,
            Padding = new Padding(8, 2, 8, 2),
            Enabled = false
        };
        private readonly Button _explainButton = new Button
        {
            Text = "Explain",
            AutoSize = true,
            Padding = new Padding(8, 2, 8, 2),
            Enabled = false
        };
        private readonly Label _queryHintLabel = new Label
        {
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Padding = new Padding(8, 6, 0, 0),
            Text = "Edit FetchXML here and click Run."
        };

        private readonly DataGridView _resultsGrid = new DataGridView
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells,
            ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableAlwaysIncludeHeaderText
        };
        private readonly Label _rowCountLabel = new Label
        {
            AutoSize = true,
            Padding = new Padding(4, 6, 0, 0),
            Text = "0 rows"
        };
        private readonly Button _resultsExplainButton = new Button
        {
            Text = "Explain",
            AutoSize = true,
            Padding = new Padding(8, 2, 8, 2),
            Enabled = false
        };
        private readonly Button _exportCsvButton = new Button
        {
            Text = "Export CSV",
            AutoSize = true,
            Padding = new Padding(8, 2, 8, 2),
            Enabled = false
        };

        private readonly TextBox _logBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            Font = new Font("Consolas", 9f)
        };

        // Status bar
        private readonly StatusStrip _statusStrip = new StatusStrip();
        private readonly ToolStripStatusLabel _connectionStatusLabel = new ToolStripStatusLabel("Not connected") { Spring = false };
        private readonly ToolStripStatusLabel _modelStatusLabel = new ToolStripStatusLabel("Model: not configured") { Spring = false };
        private readonly ToolStripStatusLabel _metadataStatusLabel = new ToolStripStatusLabel("Metadata: not loaded") { Spring = false };
        private readonly ToolStripStatusLabel _busyStatusLabel = new ToolStripStatusLabel("Idle")
        {
            Spring = true,
            TextAlign = ContentAlignment.MiddleRight
        };

        private readonly SchemaService _schemaService = new SchemaService();
        private readonly QueryRunner _queryRunner;
        private readonly ChatOrchestrator _orchestrator;

        private AiSettings _settings = new AiSettings();
        private CancellationTokenSource _activeWorkCts;
        private QueryRunResult _lastRunResult;
        private string _lastExecutedQuery = string.Empty;
        private bool _hasConversationActivity;
        private bool _isBusy;
        private IOrganizationService _welcomedConnectionService;

        public QueryCopilotControl()
        {
            // Set a reasonable default size for the control
            Size = new Size(1100, 700);

            _queryRunner = new QueryRunner(_schemaService);
            _orchestrator = new ChatOrchestrator(_schemaService, _queryRunner);

            BuildToolbar();
            BuildLeftChatPane();
            BuildRightTabsPane();
            BuildStatusBar();

            Controls.Add(_split);
            Controls.Add(_toolbar);
            Controls.Add(_statusStrip);

            // Don't set _split.Size here - let the layout system handle it
            // The SplitterDistance will be configured on first size change via OnSplitSizeChanged

            _split.SizeChanged += OnSplitSizeChanged;

            WireEvents();

            Load += OnControlLoad;
            OnCloseTool += OnControlClose;
        }

        private void BuildToolbar()
        {
            _toolbar.Items.Add(_settingsButton);
            _toolbar.Items.Add(_reloadMetadataButton);
            _toolbar.Items.Add(_newChatToolbarButton);
            _toolbar.Items.Add(new ToolStripSeparator());
            _toolbar.Items.Add(_whoAmIButton);
        }

        private void BuildLeftChatPane()
        {
            var leftContainer = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };

            var chatHeader = new Label
            {
                Dock = DockStyle.Top,
                Height = 22,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
                Text = "Chat"
            };

            var inputContainer = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 104,
                Padding = new Padding(0, 6, 0, 0)
            };

            var inputHint = new Label
            {
                Dock = DockStyle.Top,
                Height = 18,
                ForeColor = SystemColors.GrayText,
                Font = new Font("Segoe UI", 8.5f),
                Text = "Ask in plain language (Enter = Send, Shift+Enter = New line):"
            };

            var buttonRow = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 36,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(0, 4, 0, 0)
            };
            buttonRow.Controls.Add(_sendButton);
            buttonRow.Controls.Add(_cancelButton);
            buttonRow.Controls.Add(_newChatButton);

            inputContainer.Controls.Add(_promptInput);
            inputContainer.Controls.Add(buttonRow);
            inputContainer.Controls.Add(inputHint);

            leftContainer.Controls.Add(_chatTranscript);
            leftContainer.Controls.Add(inputContainer);
            leftContainer.Controls.Add(chatHeader);

            _split.Panel1.Controls.Add(leftContainer);
        }

        private void BuildRightTabsPane()
        {
            _queryTab = new TabPage("Query") { Padding = new Padding(8) };
            var queryButtons = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(0, 0, 0, 6)
            };
            queryButtons.Controls.Add(_copyQueryButton);
            queryButtons.Controls.Add(_runQueryButton);
            queryButtons.Controls.Add(_explainButton);
            queryButtons.Controls.Add(_queryHintLabel);

            _queryTab.Controls.Add(_queryEditor);
            _queryTab.Controls.Add(queryButtons);

            _resultsTab = new TabPage("Results") { Padding = new Padding(8) };
            var resultsBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(0, 0, 0, 6)
            };
            resultsBar.Controls.Add(_resultsExplainButton);
            resultsBar.Controls.Add(_exportCsvButton);
            resultsBar.Controls.Add(_rowCountLabel);

            _resultsTab.Controls.Add(_resultsGrid);
            _resultsTab.Controls.Add(resultsBar);

            _logTab = new TabPage("Log") { Padding = new Padding(8) };
            _logTab.Controls.Add(_logBox);

            _rightTabs.TabPages.Add(_queryTab);
            _rightTabs.TabPages.Add(_resultsTab);
            _rightTabs.TabPages.Add(_logTab);

            var rightContainer = new Panel { Dock = DockStyle.Fill, Padding = new Padding(4, 8, 8, 8) };
            rightContainer.Controls.Add(_rightTabs);
            _split.Panel2.Controls.Add(rightContainer);
        }

        private void BuildStatusBar()
        {
            _connectionStatusLabel.BorderSides = ToolStripStatusLabelBorderSides.Right;
            _modelStatusLabel.BorderSides = ToolStripStatusLabelBorderSides.Right;
            _metadataStatusLabel.BorderSides = ToolStripStatusLabelBorderSides.Right;

            _statusStrip.Items.Add(_connectionStatusLabel);
            _statusStrip.Items.Add(_modelStatusLabel);
            _statusStrip.Items.Add(_metadataStatusLabel);
            _statusStrip.Items.Add(_busyStatusLabel);
        }

        private void WireEvents()
        {
            _settingsButton.Click += OnSettingsClick;
            _reloadMetadataButton.Click += (s, e) => ExecuteMethod(ReloadMetadata);
            _newChatToolbarButton.Click += (s, e) => StartNewChat();
            _newChatButton.Click += (s, e) => StartNewChat();
            _whoAmIButton.Click += (s, e) => ExecuteMethod(RunWhoAmI);

            _sendButton.Click += (s, e) => ExecuteMethod(RunSendPrompt);
            _cancelButton.Click += (s, e) => CancelActiveWork();

            _promptInput.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter && !e.Shift)
                {
                    e.SuppressKeyPress = true;
                    e.Handled = true;
                    if (_sendButton.Enabled)
                    {
                        ExecuteMethod(RunSendPrompt);
                    }
                }
            };

            _queryEditor.TextChanged += (s, e) => UpdateQueryActionButtons();
            _copyQueryButton.Click += OnCopyQueryClick;
            _runQueryButton.Click += (s, e) => ExecuteMethod(RunCurrentQuery);
            _explainButton.Click += (s, e) => RunExplainResults();
            _resultsExplainButton.Click += (s, e) => RunExplainResults();
            _exportCsvButton.Click += OnExportCsvClick;
        }

        private bool _splitLayoutConfigured = false;

        private void OnSplitSizeChanged(object sender, EventArgs e)
        {
            // Configure layout on first meaningful size change (when width > minimum required)
            if (!_splitLayoutConfigured && _split.ClientSize.Width > 300)
            {
                _splitLayoutConfigured = true;
                var availableWidth = _split.ClientSize.Width - _split.SplitterWidth;
                var proportionalDistance = Math.Max(1, (int)(availableWidth * 0.4));
                ConfigureSplitLayout(proportionalDistance);
            }
            else if (_splitLayoutConfigured)
            {
                ConfigureSplitLayout();
            }
        }

        private void ConfigureSplitLayout(int? preferredDistance = null)
        {
            try
            {
                var clientWidth = _split.ClientSize.Width;
                var availablePanelWidth = clientWidth - _split.SplitterWidth;

                // If we don't have enough width, skip layout.
                if (clientWidth <= 0 || availablePanelWidth <= 1)
                {
                    return;
                }

                // Reset the minimums first. Setting a minimum larger than the
                // current SplitterDistance throws:
                // "SplitterDistance must be between Panel1MinSize and
                // Width - Panel2MinSize."
                _split.Panel1MinSize = 0;
                _split.Panel2MinSize = 0;

                var distance = preferredDistance ?? _split.SplitterDistance;
                distance = Math.Max(1, Math.Min(distance, availablePanelWidth - 1));

                // Set the distance before the minimums, then keep each
                // minimum within the space actually available on its side.
                // This also stays valid when XrmToolBox opens the tool in a
                // narrow pane, where 260 + 320 would exceed the width.
                _split.SplitterDistance = distance;
                _split.Panel1MinSize = Math.Min(260, distance);
                _split.Panel2MinSize = Math.Min(320, availablePanelWidth - distance);
            }
            catch (Exception ex)
            {
                // If layout configuration fails, don't crash - just log it
                System.Diagnostics.Debug.WriteLine($"Failed to configure split layout: {ex.Message}");
            }
        }

        private void OnControlLoad(object sender, EventArgs e)
        {
            LoadSettings();
            UpdateStatusBar();
            if (Service != null)
            {
                AppendConnectionWelcome(Service, ConnectionDetail);
            }
            else
            {
                AppendWelcomeMessage();
            }

            if (Service != null)
            {
                _schemaService.SetService(Service);
                _queryRunner.SetService(Service);
                LoadMetadata(forceReload: false);
            }
        }

        private void OnControlClose(object sender, EventArgs e)
        {
            _activeWorkCts?.Cancel();
            _activeWorkCts?.Dispose();
            _activeWorkCts = null;
        }

        private void AppendWelcomeMessage()
        {
            if (_chatTranscript.TextLength > 0)
            {
                return;
            }

            AppendAssistantMessage(
                "Welcome to Query Copilot.",
                "Connect to a Dataverse environment, configure your LLM provider in Settings, and ask for the data you want in plain language.");
        }

        private void AppendConnectionWelcome(IOrganizationService service, ConnectionDetail detail)
        {
            if (service == null || ReferenceEquals(service, _welcomedConnectionService))
            {
                return;
            }

            _welcomedConnectionService = service;
            string orgName = string.IsNullOrWhiteSpace(detail?.OrganizationFriendlyName)
                ? "your Dataverse environment"
                : detail.OrganizationFriendlyName;
            AppendAssistantMessage(
                "Welcome to Query Copilot.",
                $"Connected to {orgName}. Ask in plain language for Dataverse data you want to explore.");
        }

        private void LoadSettings()
        {
            try
            {
                if (SettingsManager.Instance.TryLoad(typeof(QueryCopilotPlugin), out AiSettings loaded) && loaded != null)
                {
                    _settings = loaded;
                }
                else
                {
                    _settings = new AiSettings();
                }
            }
            catch (Exception ex)
            {
                _settings = new AiSettings();
                AppendLog($"Warning: Failed to load settings ({ex.Message}); using defaults.");
                LogWarning($"Failed to load QueryCopilot settings; using defaults. {ex.Message}");
            }
        }

        private void OnSettingsClick(object sender, EventArgs e)
        {
            using (var dialog = new SettingsDialog(_settings))
            {
                if (dialog.ShowDialog(FindForm()) == DialogResult.OK && dialog.ResultSettings != null)
                {
                    _settings = dialog.ResultSettings;
                    try
                    {
                        SettingsManager.Instance.Save(typeof(QueryCopilotPlugin), _settings);
                        AppendLog($"Saved settings: Provider={_settings.Provider}, Model={_settings.Model}, ResultSharing={_settings.ResultSharing}.");
                        LogInfo($"Saved QueryCopilot settings (Provider={_settings.Provider}, Model={_settings.Model}, ResultSharing={_settings.ResultSharing}).");
                    }
                    catch (Exception ex)
                    {
                        AppendLog($"Error saving settings: {ex.Message}");
                        LogError($"Failed to save QueryCopilot settings: {ex.Message}");
                        MessageBox.Show(FindForm(), $"Settings could not be saved: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }

                    UpdateStatusBar();
                }
            }
        }

        private void StartNewChat()
        {
            if (_isBusy)
            {
                return;
            }

            _orchestrator.NewChat();
            _hasConversationActivity = false;
            _lastRunResult = null;
            _lastExecutedQuery = string.Empty;
            _queryEditor.Clear();
            _resultsGrid.DataSource = null;
            _rowCountLabel.Text = "0 rows";
            _chatTranscript.Clear();
            if (Service != null && !ReferenceEquals(Service, _welcomedConnectionService))
            {
                AppendConnectionWelcome(Service, ConnectionDetail);
            }
            else
            {
                AppendWelcomeMessage();
            }

            AppendLog("Started a new chat (cleared conversation history, query, and results).");
            UpdateQueryActionButtons();
            UpdateStatusBar();
        }

        private void OnCopyQueryClick(object sender, EventArgs e)
        {
            string query = _queryEditor.Text;
            if (string.IsNullOrWhiteSpace(query))
            {
                return;
            }

            Clipboard.SetText(query);
            _busyStatusLabel.Text = "Query copied to clipboard";
        }

        private void OnExportCsvClick(object sender, EventArgs e)
        {
            if (_lastRunResult?.Table == null || _lastRunResult.Table.Rows.Count == 0)
            {
                MessageBox.Show(FindForm(), "There are no query result rows to export.", "Export CSV", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            using (var dialog = new SaveFileDialog
            {
                Title = "Export Query Results to CSV",
                Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*",
                DefaultExt = "csv",
                AddExtension = true,
                FileName = $"query-results-{DateTime.Now:yyyyMMdd-HHmmss}.csv"
            })
            {
                if (dialog.ShowDialog(FindForm()) != DialogResult.OK || string.IsNullOrWhiteSpace(dialog.FileName))
                {
                    return;
                }

                try
                {
                    WriteDataTableToCsv(_lastRunResult.Table, dialog.FileName);
                    int exportedCount = _lastRunResult.Table.Rows.Count;
                    _busyStatusLabel.Text = $"Exported {exportedCount} row(s) to CSV";
                    AppendLog($"Exported {exportedCount} row(s) to {Path.GetFileName(dialog.FileName)}.");
                    LogInfo($"Exported {exportedCount} query result row(s) to CSV.");
                }
                catch (Exception ex)
                {
                    AppendLog($"CSV export failed: {ex.Message}");
                    LogError($"CSV export failed: {ex.Message}");
                    MessageBox.Show(FindForm(), $"Could not export CSV: {ex.Message}", "Export Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private static void WriteDataTableToCsv(DataTable table, string filePath)
        {
            using (var writer = new StreamWriter(filePath, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)))
            {
                string[] headers = table.Columns
                    .Cast<DataColumn>()
                    .Select(c => EscapeCsvField(c.ColumnName))
                    .ToArray();
                writer.WriteLine(string.Join(",", headers));

                foreach (DataRow row in table.Rows)
                {
                    string[] fields = new string[table.Columns.Count];
                    for (int i = 0; i < table.Columns.Count; i++)
                    {
                        object val = row[i];
                        fields[i] = val == null || val == DBNull.Value
                            ? string.Empty
                            : EscapeCsvField(val.ToString());
                    }

                    writer.WriteLine(string.Join(",", fields));
                }
            }
        }

        private static string EscapeCsvField(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            bool mustQuote = value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0;
            if (!mustQuote)
            {
                return value;
            }

            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        private void ReloadMetadata()
        {
            if (_isBusy)
            {
                return;
            }

            _schemaService.Invalidate();
            UpdateStatusBar();
            LoadMetadata(forceReload: true);
        }

        private void LoadMetadata(bool forceReload)
        {
            if (Service == null)
            {
                _metadataStatusLabel.Text = "Metadata: not connected";
                return;
            }

            _schemaService.SetService(Service);
            _queryRunner.SetService(Service);
            if (!forceReload && _schemaService.IsLoaded)
            {
                UpdateStatusBar();
                return;
            }

            AppendLog("Loading Dataverse table metadata...");

            RunCancellableWork(
                "Loading Dataverse metadata...",
                "Loading Dataverse metadata...",
                ct =>
                {
                    _schemaService.LoadEntitiesAsync(ct).GetAwaiter().GetResult();
                    return null;
                },
                args =>
                {
                    if (args.Error != null)
                    {
                        if (args.Error is OperationCanceledException)
                        {
                            AppendLog("Metadata load cancelled.");
                            _metadataStatusLabel.Text = "Metadata: cancelled";
                            return;
                        }

                        AppendLog($"Metadata load failed: {args.Error.Message}");
                        LogError($"Failed to load Dataverse metadata: {args.Error.Message}");
                        _metadataStatusLabel.Text = "Metadata: load failed";
                        return;
                    }

                    AppendLog($"Loaded {_schemaService.EntityCount} Dataverse tables.");
                    LogInfo($"Loaded {_schemaService.EntityCount} Dataverse tables into schema cache.");
                });
        }

        private void RunSendPrompt()
        {
            if (_isBusy)
            {
                return;
            }

            string userMessage = _promptInput.Text?.Trim();
            if (string.IsNullOrWhiteSpace(userMessage))
            {
                return;
            }

            if (Service == null)
            {
                AppendAssistantError("Not connected to a Dataverse environment. Connect in XrmToolBox first.");
                return;
            }

            if (!TryCreateLlmProvider(out ILlmProvider llmProvider))
            {
                return;
            }

            _hasConversationActivity = true;
            _promptInput.Clear();
            AppendUserMessage(userMessage);

            _schemaService.SetService(Service);
            _queryRunner.SetService(Service);
            int schemaTableCount = _settings.SchemaTableCount > 0 ? _settings.SchemaTableCount : 8;

            AppendLog($"Sending prompt to {_settings.Provider} ({_settings.Model})...");

            RunCancellableWork(
                "Generating & validating query...",
                "Generating and validating query...",
                ct => _orchestrator
                    .GenerateAsync(
                        userMessage,
                        llmProvider,
                        schemaTableCount,
                        _settings,
                        ConnectionDetail?.OrganizationFriendlyName,
                        ct)
                    .GetAwaiter()
                    .GetResult(),
                args =>
                {
                    if (args.Error != null)
                    {
                        if (args.Error is OperationCanceledException)
                        {
                            AppendAssistantMessage("Cancelled", "Query generation was cancelled.");
                            AppendLog("Query generation cancelled.");
                            return;
                        }

                        AppendAssistantError(args.Error.Message);
                        AppendLog($"Generation error: {args.Error.Message}");
                        LogError($"Query generation failed: {args.Error.Message}");
                        return;
                    }

                    var result = (OrchestratorResult)args.Result;
                    LogOrchestratorTrace(result);
                    RenderOrchestratorResult(result);
                });
        }

        private void RenderOrchestratorResult(OrchestratorResult result)
        {
            if (!result.Success)
            {
                string detail = $"Could not generate a valid query after {result.AttemptsUsed} attempt(s).{Environment.NewLine}{result.ErrorMessage}";
                AppendAssistantMessage(
                    "Query generation failed",
                    detail,
                    codeBlock: result.LastQuery,
                    isError: true);

                if (!string.IsNullOrWhiteSpace(result.LastQuery))
                {
                    _queryEditor.Text = result.LastQuery;
                    _rightTabs.SelectedTab = _queryTab;
                }

                return;
            }

            if (result.IsClarification)
            {
                AppendAssistantMessage(
                    "Clarification needed",
                    result.Generated?.ClarifyingQuestion);
                return;
            }

            if (result.IsInfo)
            {
                AppendAssistantMessage("Information", result.Generated?.Explanation);
                return;
            }

            if (result.IsSqlUnsupported)
            {
                var sqlBody = new StringBuilder();
                if (!string.IsNullOrWhiteSpace(result.Note))
                {
                    sqlBody.AppendLine(result.Note);
                }

                if (!string.IsNullOrWhiteSpace(result.Generated?.Explanation))
                {
                    sqlBody.AppendLine(result.Generated.Explanation);
                }

                AppendAssistantMessage(
                    "SQL generated (execution not supported yet)",
                    sqlBody.ToString().Trim(),
                    codeBlock: result.Generated?.Query);

                _queryEditor.Text = result.Generated?.Query ?? string.Empty;
                _rightTabs.SelectedTab = _queryTab;
                return;
            }

            var body = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(result.Generated?.Explanation))
            {
                body.AppendLine(result.Generated.Explanation);
            }

            if (result.Generated?.Assumptions != null && result.Generated.Assumptions.Count > 0)
            {
                body.AppendLine("Assumptions:");
                foreach (string assumption in result.Generated.Assumptions)
                {
                    body.AppendLine($"• {assumption}");
                }
            }

            if (result.DryRunResult != null)
            {
                body.AppendLine($"Validated and dry-run passed ({result.DryRunResult.FormatRowCountLabel()}). Review or edit in the Query tab, then click Run.");
            }

            AppendAssistantMessage(
                "Query ready",
                body.ToString().Trim(),
                codeBlock: result.Generated?.Query);

            _queryEditor.Text = result.Generated?.Query ?? string.Empty;
            _rightTabs.SelectedTab = _queryTab;
        }

        private void RunCurrentQuery()
        {
            if (_isBusy)
            {
                return;
            }

            string queryText = _queryEditor.Text?.Trim();
            if (string.IsNullOrWhiteSpace(queryText))
            {
                MessageBox.Show(FindForm(), "The Query editor is empty.", "Query Copilot", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (!queryText.StartsWith("<", StringComparison.Ordinal))
            {
                MessageBox.Show(
                    FindForm(),
                    "Only FetchXML queries can be executed in this phase. SQL execution is not supported yet.",
                    "Query Copilot",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            _hasConversationActivity = true;
            _schemaService.SetService(Service);
            _queryRunner.SetService(Service);
            int maxRowsFetched = _settings.MaxRowsFetched > 0 ? _settings.MaxRowsFetched : 5000;

            AppendLog($"Running FetchXML query (MaxRowsFetched={maxRowsFetched})...");

            RunCancellableWork(
                "Validating & executing FetchXML...",
                "Validating and executing FetchXML...",
                ct =>
                {
                    IReadOnlyList<string> problems = _queryRunner.ValidateAsync(queryText, ct).GetAwaiter().GetResult();
                    if (problems.Count > 0)
                    {
                        return problems;
                    }

                    return _queryRunner.RunAsync(queryText, maxRowsFetched, ct).GetAwaiter().GetResult();
                },
                args =>
                {
                    if (args.Error != null)
                    {
                        if (args.Error is OperationCanceledException)
                        {
                            AppendLog("Query execution cancelled.");
                            return;
                        }

                        AppendAssistantError($"Query execution failed: {args.Error.Message}");
                        AppendLog($"Query execution failed: {args.Error.Message}");
                        LogError($"Query execution failed: {args.Error.Message}");
                        MessageBox.Show(FindForm(), args.Error.Message, "Query Execution Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }

                    if (args.Result is IReadOnlyList<string> problems)
                    {
                        string msg = "Query validation failed:" + Environment.NewLine + "- " +
                                     string.Join(Environment.NewLine + "- ", problems);
                        AppendAssistantError(msg);
                        AppendLog($"Manual Run validation failed: {string.Join("; ", problems)}");
                        MessageBox.Show(FindForm(), msg, "Validation Failed", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }

                    var runResult = (QueryRunResult)args.Result;
                    _lastRunResult = runResult;
                    _lastExecutedQuery = queryText;
                    _resultsGrid.DataSource = runResult.Table;
                    _rowCountLabel.Text = runResult.FormatRowCountLabel();
                    _rightTabs.SelectedTab = _resultsTab;
                    UpdateQueryActionButtons();

                    AppendLog($"Query returned {runResult.FormatRowCountLabel()}.");
                });
        }

        private void RunExplainResults()
        {
            if (_isBusy)
            {
                return;
            }

            if (_lastRunResult == null)
            {
                MessageBox.Show(FindForm(), "Run a FetchXML query first to explain its results.", "Query Copilot", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (!TryCreateLlmProvider(out ILlmProvider llmProvider))
            {
                return;
            }

            _hasConversationActivity = true;
            QueryRunResult resultSnapshot = _lastRunResult;
            string querySnapshot = _lastExecutedQuery;
            AiSettings settingsSnapshot = _settings.Clone();

            AppendLog($"Explaining {resultSnapshot.RowCount} row(s) using ResultSharing={settingsSnapshot.ResultSharing}...");

            RunCancellableWork(
                $"Explaining results ({settingsSnapshot.ResultSharing})...",
                $"Explaining results ({settingsSnapshot.ResultSharing})...",
                ct => _orchestrator
                    .ExplainAsync(querySnapshot, resultSnapshot, settingsSnapshot, llmProvider, ct)
                    .GetAwaiter()
                    .GetResult(),
                args =>
                {
                    if (args.Error != null)
                    {
                        if (args.Error is OperationCanceledException)
                        {
                            AppendAssistantMessage("Cancelled", "Explanation request was cancelled.");
                            AppendLog("Explain cancelled.");
                            return;
                        }

                        AppendAssistantError($"Explain failed: {args.Error.Message}");
                        AppendLog($"Explain failed: {args.Error.Message}");
                        LogError($"Explain failed: {args.Error.Message}");
                        return;
                    }

                    string explanation = (string)args.Result;
                    AppendAssistantMessage("Results explanation", explanation);
                    AppendLog($"Explanation completed (ResultSharing={settingsSnapshot.ResultSharing}, RowCount={resultSnapshot.RowCount}).");
                });
        }

        private bool TryCreateLlmProvider(out ILlmProvider llmProvider)
        {
            try
            {
                llmProvider = LlmFactory.Create(_settings);
                return true;
            }
            catch (LlmException ex)
            {
                llmProvider = null;
                AppendAssistantError(ex.Message);
                AppendLog($"LLM configuration check failed: {ex.Message}");
                _busyStatusLabel.Text = "LLM settings required";
                return false;
            }
        }

        private void RunCancellableWork(
            string statusText,
            string spinnerMessage,
            Func<CancellationToken, object> work,
            Action<RunWorkerCompletedEventArgs> onCompleted)
        {
            CancellationTokenSource cts = ResetActiveCts();
            SetBusyState(true, statusText);

            WorkAsync(new WorkAsyncInfo
            {
                Message = spinnerMessage,
                IsCancelable = true,
                Work = (worker, args) =>
                {
                    using (var cancelWatcher = new System.Threading.Timer(_ =>
                    {
                        try
                        {
                            if (worker.CancellationPending)
                            {
                                cts.Cancel();
                            }
                        }
                        catch (ObjectDisposedException)
                        {
                        }
                    }, null, 200, 200))
                    {
                        args.Result = work(cts.Token);
                    }
                },
                PostWorkCallBack = args =>
                {
                    if (IsDisposed)
                    {
                        return;
                    }

                    SetBusyState(false, "Idle");
                    UpdateStatusBar();
                    onCompleted(args);
                }
            });
        }

        private void LogOrchestratorTrace(OrchestratorResult result)
        {
            AppendLog($"Schema tables selected ({result.SelectedSchemaTables.Count}): {string.Join(", ", result.SelectedSchemaTables)}");
            foreach (string trace in result.AttemptTrace)
            {
                AppendLog($"  {trace}");
            }
        }

        private void AppendUserMessage(string text)
        {
            AppendTranscriptBlock("You", text, Color.FromArgb(20, 65, 130), codeBlock: null);
        }

        private void AppendAssistantError(string errorText)
        {
            AppendAssistantMessage("Error", errorText, codeBlock: null, isError: true);
        }

        private void AppendAssistantMessage(string subtitle, string body, string codeBlock = null, bool isError = false)
        {
            string header = string.IsNullOrWhiteSpace(subtitle)
                ? "Query Copilot"
                : $"Query Copilot — {subtitle}";

            Color headerColor = isError ? Color.Firebrick : Color.FromArgb(18, 110, 72);
            AppendTranscriptBlock(header, body, headerColor, codeBlock);
        }

        private void AppendTranscriptBlock(string header, string body, Color headerColor, string codeBlock)
        {
            if (_chatTranscript.TextLength > 0)
            {
                AppendStyledText(Environment.NewLine, _chatTranscript.Font, Color.Black);
            }

            using (var boldFont = new Font(_chatTranscript.Font, FontStyle.Bold))
            {
                AppendStyledText(header + Environment.NewLine, boldFont, headerColor);
            }

            if (!string.IsNullOrWhiteSpace(body))
            {
                AppendStyledText(body + Environment.NewLine, _chatTranscript.Font, Color.FromArgb(30, 30, 30));
            }

            if (!string.IsNullOrWhiteSpace(codeBlock))
            {
                using (var monoFont = new Font("Consolas", 9f))
                {
                    AppendStyledText(codeBlock.Trim() + Environment.NewLine, monoFont, Color.FromArgb(40, 40, 75), Color.FromArgb(245, 246, 248));
                }
            }

            _chatTranscript.SelectionStart = _chatTranscript.TextLength;
            _chatTranscript.ScrollToCaret();
        }

        private void AppendStyledText(string text, Font font, Color foreColor, Color? backColor = null)
        {
            _chatTranscript.SelectionStart = _chatTranscript.TextLength;
            _chatTranscript.SelectionLength = 0;
            _chatTranscript.SelectionFont = font;
            _chatTranscript.SelectionColor = foreColor;
            _chatTranscript.SelectionBackColor = backColor ?? _chatTranscript.BackColor;
            _chatTranscript.AppendText(text);
            _chatTranscript.SelectionBackColor = _chatTranscript.BackColor;
        }

        private void AppendLog(string message)
        {
            if (_logBox.TextLength > 200000)
            {
                _logBox.Text = _logBox.Text.Substring(_logBox.TextLength - 100000);
            }

            string line = $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}";
            _logBox.AppendText(line);
        }

        private CancellationTokenSource ResetActiveCts()
        {
            _activeWorkCts?.Cancel();
            _activeWorkCts?.Dispose();
            _activeWorkCts = new CancellationTokenSource();
            return _activeWorkCts;
        }

        private void CancelActiveWork()
        {
            _activeWorkCts?.Cancel();
            _busyStatusLabel.Text = "Cancelling...";
        }

        private void SetBusyState(bool busy, string statusText)
        {
            _isBusy = busy;
            _sendButton.Enabled = !busy;
            _newChatButton.Enabled = !busy;
            _newChatToolbarButton.Enabled = !busy;
            _reloadMetadataButton.Enabled = !busy;
            _settingsButton.Enabled = !busy;
            _whoAmIButton.Enabled = !busy;
            _cancelButton.Enabled = busy;

            UpdateQueryActionButtons();

            if (!string.IsNullOrEmpty(statusText))
            {
                _busyStatusLabel.Text = statusText;
            }
        }

        private void UpdateQueryActionButtons()
        {
            bool hasQuery = !string.IsNullOrWhiteSpace(_queryEditor.Text);
            bool canExplain = !_isBusy && _lastRunResult != null;
            bool canExport = !_isBusy && _lastRunResult?.Table != null && _lastRunResult.Table.Rows.Count > 0;
            _copyQueryButton.Enabled = hasQuery;
            _runQueryButton.Enabled = !_isBusy && hasQuery;
            _explainButton.Enabled = canExplain;
            _resultsExplainButton.Enabled = canExplain;
            _exportCsvButton.Enabled = canExport;
        }

        private void UpdateStatusBar()
        {
            _connectionStatusLabel.Text = Service != null && ConnectionDetail != null
                ? $"Connected: {ConnectionDetail.OrganizationFriendlyName}"
                : Service != null ? "Connected" : "Not connected";

            string modelText = string.IsNullOrWhiteSpace(_settings.Model)
                ? $"{_settings.Provider} (no model)"
                : $"{_settings.Provider}: {_settings.Model}";
            _modelStatusLabel.Text = $"LLM: {modelText}";

            _metadataStatusLabel.Text = _schemaService.IsLoaded
                ? $"Metadata: {_schemaService.EntityCount} tables ({_schemaService.DetailedEntityCount} detailed)"
                : "Metadata: not loaded";
        }

        private void RunWhoAmI()
        {
            WorkAsync(new WorkAsyncInfo
            {
                Message = "Calling WhoAmI...",
                Work = (worker, args) => { args.Result = (WhoAmIResponse)Service.Execute(new WhoAmIRequest()); },
                PostWorkCallBack = args =>
                {
                    if (args.Error != null)
                    {
                        MessageBox.Show(FindForm(), args.Error.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return;
                    }

                    var r = (WhoAmIResponse)args.Result;
                    AppendLog($"WhoAmI succeeded: UserId={r.UserId}, Org={ConnectionDetail?.OrganizationFriendlyName}");
                    UpdateStatusBar();
                    MessageBox.Show(
                        FindForm(),
                        $"Connected as {r.UserId} to {ConnectionDetail?.OrganizationFriendlyName}",
                        "Connection OK",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                }
            });
        }

        public override void UpdateConnection(IOrganizationService newService, ConnectionDetail detail,
                                              string actionName, object parameter)
        {
            base.UpdateConnection(newService, detail, actionName, parameter);

            _activeWorkCts?.Cancel();
            _schemaService.Invalidate();
            _schemaService.SetService(newService);
            _queryRunner.SetService(newService);

            string orgName = detail?.OrganizationFriendlyName ?? "new environment";
            if (_hasConversationActivity)
            {
                DialogResult clearChoice = MessageBox.Show(
                    FindForm(),
                    $"Connection changed to '{orgName}'. Do you want to clear the current chat and results?",
                    "Connection Changed",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);

                if (clearChoice == DialogResult.Yes)
                {
                    StartNewChat();
                }
                else
                {
                    _lastRunResult = null;
                    _lastExecutedQuery = string.Empty;
                    AppendAssistantMessage("Connection switched", $"Now connected to '{orgName}'. Schema cache was refreshed.");
                }
            }

            if (newService == null)
            {
                _welcomedConnectionService = null;
            }
            else
            {
                AppendConnectionWelcome(newService, detail);
            }

            UpdateQueryActionButtons();
            UpdateStatusBar();

            if (newService != null)
            {
                AppendLog($"Connected to {orgName}. Schema cache invalidated.");
                LoadMetadata(forceReload: true);
            }
        }
    }
}
