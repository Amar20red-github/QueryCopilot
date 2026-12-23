# Query Copilot for XrmToolBox

**Query Copilot** is a read-only XrmToolBox plugin that converts plain-language requests into validated, runnable Dataverse **FetchXML** queries using your own LLM provider (**BYOM** — Bring Your Own Model).

**Any model. Validated. Private by default.** Query Copilot is chat-first and dead simple: ask in plain English, get FetchXML that has been checked against your live environment and automatically repaired if it fails. It works with Anthropic and any OpenAI-compatible provider — including Groq, Gemini, and local models via Ollama or LM Studio, so you can run it free or fully private. By default only table schema is sent to your AI provider; result rows are never sent unless you change the Result sharing setting.

Query Copilot is not a replacement for a visual query builder — it is the fastest way from a question to a working query. Build the first draft here, then refine it wherever you like.

## Features
- **Schema-aware FetchXML generation:** Loads lightweight table metadata on connect, lazily loads attributes/options/relationships for relevant tables, and keeps conversation tables across follow-ups.
- **Automatic validation & dry-run repair:** Validates generated FetchXML against live Dataverse metadata (no `<all-attributes/>`, valid tables/columns/joins), executes a `top="1"` dry run (or real aggregate query), and feeds exact errors back to the model up to 3 retries.
- **Interactive split-pane workspace:**
  - **Chat:** Multi-turn conversation with `Enter` to send (`Shift+Enter` for newline), `Cancel`, and `New chat`.
  - **Query:** Editable monospace FetchXML editor with `Copy`, `Run`, and `Explain`.
  - **Results:** Formatted `DataGridView` (`FormattedValues` & `AliasedValue`), paged up to `MaxRowsFetched`, with `Export CSV` (UTF-8 BOM).
  - **Log:** Non-sensitive trace of schema selection, retry attempts, and row counts.
- **Bring Your Own Model (BYOM):**
  - **Anthropic** (`https://api.anthropic.com`, `/v1/messages`)
  - **OpenAI-compatible** (`https://api.openai.com/v1`, Ollama `http://localhost:11434/v1`, LM Studio, etc.)
- **Security & Privacy:**
  - **Read-only Dataverse access:** Only calls `RetrieveMetadataChanges` and `RetrieveMultiple`.
  - **Encrypted API keys:** Stored using Windows DPAPI (`DataProtectionScope.CurrentUser`) via XrmToolBox `SettingsManager`.
  - **ResultSharing modes** for the optional `Explain` step: `SchemaOnly` (default — column names & row count only), `SampleRows`, or `AllRows` (with prompt-injection defense treating record data as untrusted).

## Setup in XrmToolBox
1. Connect to a Dataverse / Dynamics 365 environment in XrmToolBox.
2. Open **Query Copilot** from the plugins list.
3. Click **Settings** on the toolbar:
   - Choose **Provider** (`Anthropic` or `OpenAICompatible`).
   - Verify **Base URL** (for local Ollama use `http://localhost:11434/v1`).
   - Enter your **Model ID** (e.g. `claude-sonnet-4-20250514`, `gpt-4o`, `qwen2.5-coder:14b`).
   - Enter your **API Key** (optional for local OpenAI-compatible servers).
   - Review **Result sharing (Explain)** (defaults to `SchemaOnly`).
   - Click **Test connection**, then **Save**.
4. Type a plain-language request (see `GOLDEN_PROMPTS.md` for 30 examples), inspect/edit the generated FetchXML, and click **Run**.

## Building from Source
Prerequisites: .NET SDK / Visual Studio with `.NET Framework 4.8` targeting pack, and XrmToolBox installed at `C:\Development\D365 Tools\XrmToolbox` (or override `-p:XrmToolBoxPath=...`).

```powershell
# Restore (use --source "$env:USERPROFILE\.nuget\packages" if working offline)
dotnet restore QueryCopilot\QueryCopilot.csproj

# Build Debug (automatically copies QueryCopilot.dll and .pdb to $(XrmToolBoxPath)\Plugins)
dotnet build QueryCopilot\QueryCopilot.csproj --no-restore

# Run unit tests
dotnet test QueryCopilot.Tests\QueryCopilot.Tests.csproj --no-restore
```

## Creating the XrmToolBox Store `.nupkg`
1. Build Release:
   ```powershell
   dotnet build QueryCopilot\QueryCopilot.csproj -c Release --no-restore
   ```
2. Pack using `QueryCopilot.nuspec`:
   ```powershell
   dotnet pack QueryCopilot\QueryCopilot.csproj -c Release --no-build -p:NuspecFile=QueryCopilot.nuspec -o .\artifacts
   ```
   Or with `nuget.exe`:
   ```powershell
   nuget pack QueryCopilot\QueryCopilot.nuspec -OutputDirectory .\artifacts
   ```
   The package places `QueryCopilot.dll` under `lib\net48\Plugins\`. Any future non-XrmToolBox dependency DLLs should be placed under `lib\net48\Plugins\QueryCopilot\`.
