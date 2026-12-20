# Query Copilot for XrmToolBox

Describe the Dataverse data you want in plain language and get validated, runnable FetchXML queries — with optional AI explanations of your results.

Query Copilot is an XrmToolBox plugin by Amarjeet Singh. It is **read-only**: it never creates, updates, or deletes data in your environment.

## How it works

1. Connect to your Dataverse environment in XrmToolBox and open **Query Copilot**.
2. In Settings, choose your AI provider and add your own API key:
   - **Anthropic**, or
   - any **OpenAI-compatible** provider (OpenAI, Ollama, LM Studio, and similar).
3. Ask for data in plain language, for example: *"Show me the top 10 active accounts with their revenue."*
4. Query Copilot generates FetchXML using your environment's table schema, validates it against live metadata, and dry-runs it. If validation fails, the exact error is sent back to the model to repair the query (up to 3 attempts).
5. Review or edit the FetchXML, then run it. Results are paged, and you can export them to CSV.
6. Ask follow-up questions in the same chat, or use **Explain** to get a plain-language explanation of a query or its results.

## Bring your own model (BYOM)

Query Copilot does not include an AI subscription. You supply your own API key for the provider you choose, and any usage charges are between you and that provider. Local models through Ollama or LM Studio are supported if you prefer to keep everything on your own machine.

Your API key is stored encrypted on your machine using Windows DPAPI. It is never sent anywhere except to the AI provider you configure.

## Privacy

To generate a query, Query Copilot sends table schema information (table and column names and related metadata) to the AI provider you configure.

Result rows are **not** sent by default. The Result sharing setting defaults to **SchemaOnly**. You can change it to send sample rows or all rows when asking for explanations — only do this if your organisation's data policies allow it, and check your AI provider's data-use terms, especially on free tiers.

## Features

- Schema-aware FetchXML generation from plain language
- Automatic validation and dry-run repair against live Dataverse metadata
- Anthropic and OpenAI-compatible provider support (including local models)
- Read-only Dataverse access
- Editable FetchXML with Copy, Run, and Explain
- Paged results with CSV export (UTF-8)
- Aggregate query support
- DPAPI-encrypted API key storage

## Requirements

- XrmToolBox
- A Dataverse environment connection
- Your own API key for Anthropic or an OpenAI-compatible provider, or a local model via Ollama / LM Studio

## Licence

MIT
