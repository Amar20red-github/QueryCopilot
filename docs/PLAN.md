# Query Copilot (XrmToolBox Plugin) — Architecture, Context & Implementation Plan

> **Purpose:** Single source of truth for resuming development of **Query Copilot** across sessions.
> **Last Updated:** 2026-12-13
> **Current Status:** **Steps 1–10 completed (Release `.nupkg` packed, Debug deployed, 19/19 MSTest unit tests passing).** Step 11 (Dataverse MCP SQL) is optional and only started if requested.

---

## 1. Project & Environment Context

### Paths
- **Workspace / Solution Root:** `C:\Development\Antigravity\Projects\XRMToolbox_Plugins\QueryCopilot\`
  - Solution file: `QueryCopilot.slnx` (XML solution format)
  - Unused legacy folder from original template: `packages\` (no longer referenced by `PackageReference`)
- **Plugin Project:** `C:\Development\Antigravity\Projects\XRMToolbox_Plugins\QueryCopilot\QueryCopilot\QueryCopilot.csproj`
- **XrmToolBox Installation:** `C:\Development\D365 Tools\XrmToolbox\`
  - Target executable (F5 debug profile in `Properties\launchSettings.json`): `C:\Development\D365 Tools\XrmToolbox\XrmToolBox.exe`
  - Post-build deployment folder: `C:\Development\D365 Tools\XrmToolbox\Plugins\` (receives ONLY `QueryCopilot.dll` and `QueryCopilot.pdb`)

### Project Configuration & Build Facts (`QueryCopilot.csproj`)
- **SDK-style:** `<Project Sdk="Microsoft.NET.Sdk">`, `TargetFramework` = `net48`, `LangVersion` = `latest`, `OutputType` = `Library`.
- **NuGet & Reference Workarounds (Verified on Disk):**
  1. `XrmToolBoxPackage` `1.2026.9.78` depends transitively on `MscrmTools.Xrm.Connection >= 1.2025.7.63`, while `XrmToolBox.Extensibility.dll` (`1.2026.9.78`) was compiled against `McTools.Xrm.Connection, Version=1.2025.9.64`. To prevent `CS1705`, `QueryCopilot.csproj` excludes the `1.2025.7.63` package assets (`<PackageReference Include="MscrmTools.Xrm.Connection" Version="1.2025.7.63" ExcludeAssets="all" />`) and references `$(XrmToolBoxPath)\McTools.Xrm.Connection.dll` and `McTools.Xrm.Connection.WinForms.dll` (`1.2025.9.64`, `<Private>false</Private>`).
  2. `Microsoft.NETFramework.ReferenceAssemblies` is pinned to `1.0.0` (`PrivateAssets="all"`) because `https://api.nuget.org/v3/index.json` currently fails TLS chain validation (`PartialChain`) on this machine and `1.0.0` is in `C:\Users\amar5\.nuget\packages`.
  3. Framework references: `System.ComponentModel.Composition`, `System.Drawing`, `System.Net.Http`, `System.Security`, `System.Windows.Forms`.
  4. Build command when offline:
     ```powershell
     dotnet build QueryCopilot\QueryCopilot.csproj --no-restore
     ```
     (Or `dotnet restore ... --source "$env:USERPROFILE\.nuget\packages"` before building.)
- **XrmToolBox Plugin Loading Note:** Non-portable XrmToolBox installs default to `%AppData%\MscrmTools\XrmToolBox\Plugins`. Launch with `/overridepath:"C:\Development\D365 Tools\XrmToolbox"` (or run portable) if XrmToolBox does not scan `<exe>\Plugins`.

### Verified SDK & XrmToolBox API Signatures
- **`XrmToolBox.Extensibility.SettingsManager` (`1.2026.9.78`):**
  - `SettingsManager.Instance` (`get_Instance()`)
  - `bool TryLoad<T>(Type pluginType, out T settingsObject, string name = null)`
  - `void Save(Type pluginType, object settings, string name = null)`
- **`PluginControlBase`:** `LogInfo(string, params object[])`, `LogWarning(string, params object[])`, `LogError(string, params object[])`, `ExecuteMethod(Action)`, `WorkAsync(WorkAsyncInfo)`, `Service`, `ConnectionDetail`, `UpdateConnection(...)`.
- **`WorkAsyncInfo`:** `Message`, `IsCancelable`, `Work`, `PostWorkCallBack`, `ProgressChanged`, `AsyncArgument`, `Host`.
- **`.NET Framework 4.8` quirk:** `HttpStatusCode.TooManyRequests` does not exist in `net48`; check `(int)response.StatusCode == 429`.
- **Namespace collision:** Both `System.Windows.Forms` and `Microsoft.Xrm.Sdk` define `Label`; use `using Label = System.Windows.Forms.Label;` where both are imported.

---

## 2. Non-Negotiable Rules & Constraints

1. **Workflow:** Do **ONE** build step per reply; stop after each step and wait for the user to build, test, and say `"next"`.
2. **Scope:** Work only inside `C:\Development\Antigravity\Projects\XRMToolbox_Plugins\QueryCopilot\`. Do not run `XrmToolBox.exe`.
3. **Dependencies:** Do NOT add NuGet packages without asking the user first (with reason + exact version). Use XrmToolBox's existing `Newtonsoft.Json` (13.x), `System.Text.Json` (8.x), `System.Memory`, `System.Net.Http`, and Dataverse SDK assemblies. Do NOT copy dependency DLLs into `Plugins\`.
4. **LLM Calls:** Plain `HttpClient` + `Newtonsoft.Json`. No `Microsoft.Extensions.AI` and no MCP SDK until optional Step 11.
5. **Networking & Async:**
   - One shared static `HttpClient` (`Timeout = Timeout.InfiniteTimeSpan` + per-request linked 120s `CancellationTokenSource`).
   - `ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12` (never remove protocols).
   - No `async void` except UI event handlers.
   - Use `ExecuteMethod(...)` for connection-dependent actions and `WorkAsync(...)` for long work. Never block UI thread; all UI updates on UI thread; support cancellation everywhere.
6. **Read-Only Dataverse Guarantee:** Only call `RetrieveMultiple(new FetchExpression(...))` and `RetrieveMetadataChangesRequest`. Never create, update, delete, or execute arbitrary requests.
7. **Testability:** Keep business logic behind interfaces (`ISchemaProvider`, `IQueryExecutor`, `ILlmProvider`) so it is unit-testable without XrmToolBox.
8. **Security & Privacy:**
   - Encrypt API keys with DPAPI (`ProtectedData`, `DataProtectionScope.CurrentUser`) via `SecretProtector`.
   - Persist via `SettingsManager.Instance`.
   - Never log API keys, tokens, or record data (`LogInfo`/`LogWarning`/`LogError` only for non-sensitive events).
   - `ResultSharing` (`SchemaOnly` [default] | `SampleRows` | `AllRows`) governs the Explain step.
   - Record data sent to the LLM in Explain is **UNTRUSTED** — system prompt must instruct the model to treat data as data only and ignore any instructions inside it.
   - Sanitize all user-facing error messages so API keys never appear.
9. **No API Guessing:** Always verify unfamiliar XrmToolBox / Dataverse SDK / MSAL APIs via reflection on the referenced assemblies first; report exact compiler errors rather than guessing.
10. **Code-Only WinForms:** No `.Designer.cs` / `.resx` files. Complete, compile-ready files only (no TODOs or placeholders).

---

## 3. Target Architecture & Current File Inventory

### Implemented Files (Steps 1–5)
- `QueryCopilot\QueryCopilot.csproj` — SDK-style `net48` project + post-build copy of `.dll`/`.pdb` to `C:\Development\D365 Tools\XrmToolbox\Plugins`.
- `QueryCopilot\Properties\launchSettings.json` — VS `F5` executable profile for `XrmToolBox.exe`.
- `QueryCopilot\QueryCopilotPlugin.cs` — MEF export (`IXrmToolBoxPlugin`) inheriting `PluginBase`.
- `QueryCopilot\QueryCopilotControl.cs` — Full split-pane `PluginControlBase` UI (left: styled `RichTextBox` chat transcript, `Enter`/`Shift+Enter` input box, Send/Cancel/New chat; right: `TabControl` with Query [Copy/Run/Explain], Results [`DataGridView` + Explain + Export CSV + row count], and Log; toolbar + `StatusStrip`; unified cancellation relay, CSV export, and connection-change prompt).
- `QueryCopilot\SettingsDialog.cs` — Code-only WinForms modal dialog: one-time schema-sharing notice, Provider (`Anthropic` | `OpenAICompatible` with BaseUrl auto-fill), Model ID, masked API key + Show toggle, `MaxTokens`, `ResultSharing` (with `AllRows` warning), `MaxRowsToSend`, `MaxRowsFetched`, `SchemaTableCount`, async `Test connection`, Save/Cancel.
- `QueryCopilot\Infrastructure\AiSettings.cs` — `AiSettings` + `ResultSharing` enum (`SchemaOnly`, `SampleRows`, `AllRows`).
- `QueryCopilot\Infrastructure\SecretProtector.cs` — DPAPI `Protect` / `Unprotect` (`DataProtectionScope.CurrentUser`).
- `QueryCopilot\Models\ChatTurn.cs` — `{ Role, Content }`.
- `QueryCopilot\Models\AttributeInfo.cs` — `OptionValueInfo`, `AttributeInfo`, `RelationshipInfo`.
- `QueryCopilot\Models\EntityInfo.cs` — `EntityInfo` (table header + lazy `Attributes` & `ManyToOneRelationships`).
- `QueryCopilot\Models\GeneratedQuery.cs` — `{ Status, Language, Query, Explanation, Assumptions, ClarifyingQuestion }`.
- `QueryCopilot\Llm\ILlmProvider.cs` — `Task<string> CompleteAsync(string systemPrompt, IReadOnlyList<ChatTurn> history, CancellationToken ct)`.
- `QueryCopilot\Llm\LlmException.cs` — Sanitized error exception with optional `HttpStatusCode?`.
- `QueryCopilot\Llm\AnthropicProvider.cs` — `POST {baseUrl}/v1/messages`, `x-api-key`, `anthropic-version: 2023-06-01`, top-level `system`, `max_tokens`, concatenates `content[]` `text` blocks.
- `QueryCopilot\Llm\OpenAiCompatibleProvider.cs` — `POST {baseUrl}/chat/completions`, optional `Bearer` key, `system` as first message, reads `choices[0].message.content`.
- `QueryCopilot\Llm\LlmFactory.cs` — Factory + internal `LlmHttpHelper` (shared static `HttpClient`, `Tls12`, 120s timeout, 401/403/404 mapping, single 429 retry honoring `Retry-After`, key redaction).
- `QueryCopilot\Services\SchemaService.cs` — `ISchemaProvider` + `SchemaService` (`RetrieveMetadataChanges` lightweight entity load skipping `IsPrivate`/`IsIntersect`, lazy batched attribute/relationship load, tokenizing + scoring + lookup expansion + conversation table retention + 25-column slicing).
- `QueryCopilot\Services\QueryRunner.cs` — `IQueryExecutor`, `QueryRunResult`, `QueryRunner` (`ValidateAsync`, `DryRunAsync` with `top="1"` rewrite skipped for aggregates, `RunAsync` with paging-cookie loop up to `MaxRowsFetched` & aggregate single-call with 50k limit note, `BuildDataTable` using `FormattedValues` & `AliasedValue` unwrapping).
- `QueryCopilot\Services\PromptBuilder.cs` — Builds generation system prompt (role, today's date, FetchXML strict rules, JSON-only output contract, schema slice) and Explain system prompt (untrusted-data prompt-injection guard + sharing level note).
- `QueryCopilot\Services\ResponseParser.cs` — Tolerates code fences/prose, extracts first balanced JSON object (string-aware), validates `status`/`language`/`query`/`clarifying_question`.
- `QueryCopilot\Services\ChatOrchestrator.cs` — `GenerateAsync` (`schema -> LLM -> parse -> validate -> dry run`, up to 3 retries feeding exact error back, SQL unsupported note, clarify handling, conversation history & entity tracking, `NewChat()`) and `ExplainAsync` (uses `ResultRedactor` + stateless Explain call).
- `QueryCopilot\Services\ResultRedactor.cs` — Redacts/limits `QueryRunResult` according to `ResultSharing` (`SchemaOnly` / `SampleRows` / `AllRows`).

- `QueryCopilot.Tests\QueryCopilot.Tests.csproj` — Separate `net48` MSTest project (`Microsoft.NET.Test.Sdk 17.10.0-preview-24080-01`, `MSTest.TestFramework 3.1.1`, `MSTest.TestAdapter 3.1.1`, `Microsoft.NETFramework.ReferenceAssemblies 1.0.0`) with 19 unit tests across `ResponseParserTests.cs`, `QueryRunnerValidationTests.cs`, `SchemaServiceTests.cs`, `ResultRedactorTests.cs`, `ChatOrchestratorTests.cs`, and `TestFakes.cs`.
- `GOLDEN_PROMPTS.md` — 30 golden prompts covering filters, relative dates, joins, outer-null joins, aggregates, follow-ups, clarification, and SQL output.

- `QueryCopilot\QueryCopilot.nuspec` — XrmToolBox Store package manifest (`lib\net48\Plugins\QueryCopilot.dll`, `icon.png`, `.NETFramework4.8` `XrmToolBox` dependency group, tags, release notes).
- `QueryCopilot\icon.png` — 128x128 PNG plugin icon.
- `README.md` — End-to-end BYOM setup, privacy/`ResultSharing` documentation, build, test, and `.nupkg` instructions.
- `artifacts\QueryCopilot.1.0.0.nupkg` — Generated Release NuGet package.

### Optional Future Work (Step 11)

---

## 4. Master TODO Checklist

### Completed
- [x] **Step 1: Skeleton & Build Setup**
  - SDK-style `net48` `QueryCopilot.csproj`, `QueryCopilotPlugin.cs`, `QueryCopilotControl.cs`, `Properties\launchSettings.json`.
  - Post-build target copying `QueryCopilot.dll` and `QueryCopilot.pdb` to `C:\Development\D365 Tools\XrmToolbox\Plugins`.
  - Verified `dotnet build` (`0 Warning(s), 0 Error(s)`).
- [x] **Step 2: BYOM LLM Settings, Security & Providers**
  - `Models\ChatTurn.cs`, `Infrastructure\AiSettings.cs`, `Infrastructure\SecretProtector.cs`.
  - `Llm\ILlmProvider.cs`, `Llm\LlmException.cs`, `Llm\AnthropicProvider.cs`, `Llm\OpenAiCompatibleProvider.cs`, `Llm\LlmFactory.cs`.
  - `SettingsDialog.cs` (with one-time privacy notice, `AllRows` warning, async `Test connection`).
  - Wired `SettingsManager.Instance.TryLoad` / `Save` in `QueryCopilotControl.cs`.
  - Verified `dotnet build` (`0 Warning(s), 0 Error(s)`).
- [x] **Step 3: Schema Models & `SchemaService`**
  - `Models\EntityInfo.cs`, `Models\AttributeInfo.cs` (`OptionValueInfo`, `AttributeInfo`, `RelationshipInfo`).
  - `Services\SchemaService.cs` (`ISchemaProvider` + `SchemaService`: lightweight load, lazy attribute/N:1 relationship load, caching, relevance scoring, lookup expansion, conversation retention, column slicing).
  - Temporary Schema Debug tab in `QueryCopilotControl.cs`.
  - Verified `dotnet build` (`0 Warning(s), 0 Error(s)`).
- [x] **Step 4: FetchXML Validation, Dry Run, Paging, Aggregates & Results Grid**
  - `Services\QueryRunner.cs` (`IQueryExecutor`, `QueryRunResult`, `QueryRunner`).
  - Temporary FetchXML Runner tab with Validate, Dry Run, Run, Cancel, and `DataGridView`.
  - Verified `dotnet build` (`0 Warning(s), 0 Error(s)`).
- [x] **Step 5: `PromptBuilder`, `ResponseParser`, `ChatOrchestrator`**
  - `Models\GeneratedQuery.cs`, `Services\PromptBuilder.cs`, `Services\ResponseParser.cs`, `Services\ChatOrchestrator.cs`.
  - Temporary Step 5 Orchestrator Test tab with `Generate Query`, `Run Generated Query`, `New Chat`, `Cancel`, and trace console.
  - Verified `dotnet build` (`0 Warning(s), 0 Error(s)`).

- [x] **Step 6: Full Chat UI Wired to Orchestrator**
  - Replaced temporary tabs in `QueryCopilotControl.cs` with split-pane WinForms UI: left chat transcript (`RichTextBox` with distinct User/Assistant styling + monospace query blocks), `Enter`/`Shift+Enter` prompt input, `Send`/`Cancel`/`New chat`; right `TabControl` (`Query` with `Copy`/`Run`, `Results` with `DataGridView` + row-count label, `Log`), toolbar (`Settings`, `Reload metadata`, `New chat`, `Test WhoAmI`), and `StatusStrip`.
  - Verified `dotnet build` (`0 Warning(s), 0 Error(s)`).

- [x] **Step 7: Explain Results with `ResultSharing` & `ResultRedactor`**
  - Added `Services\ResultRedactor.cs` (`SchemaOnly` = column names + row count + cap status only; `SampleRows` = first `MaxRowsToSend` rows; `AllRows` = all fetched rows, wrapped in `BEGIN_UNTRUSTED_DATA` / `END_UNTRUSTED_DATA`).
  - Added `PromptBuilder.BuildExplainSystemPrompt(ResultSharing)` instructing the model to treat record data as untrusted passive data and ignore embedded instructions.
  - Added `ChatOrchestrator.ExplainAsync(...)` (stateless Explain call prepending `[ResultSharing: <mode> | <included> of <total> row(s) shared]`).
  - Wired **Explain** buttons on both the `Query` and `Results` tabs in `QueryCopilotControl.cs`.
  - Verified `dotnet build` (`0 Warning(s), 0 Error(s)`).

- [x] **Step 8: Robustness & Polish**
  - Unified cancellable `WorkAsync` helper (`RunCancellableWork`) relaying both UI **Cancel** button and XrmToolBox's `worker.CancellationPending` to `CancellationTokenSource` plus `IsDisposed` guards.
  - Added RFC-4180 UTF-8 BOM **Export CSV** on the `Results` tab (disabled on empty results).
  - Updated `UpdateConnection` to preserve `AiSettings`, invalidate `SchemaService`, and prompt Yes/No to clear active chat/results when switching orgs.
  - Added `New chat` full reset (transcript, query editor, results grid, row count, `_orchestrator.NewChat()`), log buffer capping, and non-sensitive logging.
  - Verified `dotnet build` (`0 Warning(s), 0 Error(s)`).

- [x] **Step 9: Unit Tests & Golden Prompts**
  - Added `SchemaService(IEnumerable<EntityInfo>)` constructor for offline unit testing of scoring & slicing.
  - Created `QueryCopilot.Tests\QueryCopilot.Tests.csproj` (`net48`, MSTest `3.1.1` + `Microsoft.NET.Test.Sdk 17.10.0-preview-24080-01`) and added it to `QueryCopilot.slnx`.
  - Implemented 19 unit tests (`ResponseParserTests`, `QueryRunnerValidationTests`, `SchemaServiceTests`, `ResultRedactorTests`, `ChatOrchestratorTests`, and `TestFakes`) — verified `dotnet test` (`19 Passed, 0 Failed`).
  - Created `GOLDEN_PROMPTS.md` with 30 golden prompts for manual regression testing.

- [x] **Step 10: Packaging for XrmToolBox Store & Documentation**
  - Created `QueryCopilot\QueryCopilot.nuspec`, `QueryCopilot\icon.png` (128x128 PNG), and `README.md`.
  - Built Release and verified `dotnet pack` produced `artifacts\QueryCopilot.1.0.0.nupkg` with `lib/net48/Plugins/QueryCopilot.dll` and `icon.png` (`0 Warning(s)`).

### Optional / Only If Requested
- [ ] **Step 11 (OPTIONAL — only if user asks): Dataverse MCP for SQL**
  - **Scope:**
    - Endpoint: `https://<org>.crm.dynamics.com/api/mcp`.
    - Own Entra ID app registration (public client) added to allowed MCP clients in Power Platform Admin Center.
    - MSAL.NET interactive auth + `ModelContextProtocol` C# SDK (verify `net48` compatibility first!).
    - Runtime tool discovery (`tools/list`), strict allow-list of read-only tools only (`read_query`, `describe`, `search` — NEVER expose create/update/delete tools).
    - **Before adding any package:** warn user about Copilot Credit billing and AppDomain dependency-conflict risk, and ask approval with exact package versions.

---

## 5. How to Resume in a Future Session

To continue building from where we left off, start a new prompt with:
> `Read C:\Development\Antigravity\Projects\XRMToolbox_Plugins\QueryCopilot\PLAN.md. Steps 1–10 are complete; if you want optional Step 11 (Dataverse MCP SQL), confirm package/billing approval before adding packages.`

Remember to test Step 5 in XrmToolBox first if not yet verified against a live LLM + Dataverse org, and note the offline NuGet cache command (`--no-restore` or `--source "$env:USERPROFILE\.nuget\packages"`) if `api.nuget.org` still has the `PartialChain` TLS issue.
