# HR Policy Assistant

A multi-tenant RAG assistant that answers employees' HR questions **only from their company's own policy PDFs**, with a citation for every statement — built on .NET 10, Azure Functions (isolated worker), Azure AI Document Intelligence, Azure AI Search (hybrid + semantic ranker), Azure OpenAI, PostgreSQL and Angular 20.

> 🧪 Pet project. The sample company (*Northwind Labs*) and all policies in `samples/` are fictional.

| Requirement | Where |
|---|---|
| PDF upload → Service Bus → Azure Function (isolated) → Document Intelligence → chunks → embeddings → Azure AI Search | `DocumentEndpoints.UploadAsync` → `IngestDocumentFunction` → `IngestionPipeline` |
| ASP.NET Core API: hybrid search, answer with citations via Azure OpenAI, tenant filter, rate limiting | `AzureSearchRetriever`, `RagAnswerService`, `CurrentUser`, `RateLimitingSetup` |
| Feedback endpoint (👍/👎 + correction) that stores data and grows the eval set | `POST /api/feedback` → `FeedbackService` → `eval_cases` → reviewer approval → `GET /api/eval/cases/export` |
| Small eval: 28 questions with expected sources, metric "right document in top-5" | `eval/dataset/questions.jsonl`, `eval/HrPolicyAssistant.Eval` |
| Simple Angular 20 UI (standalone components, signals) | `web/` — zoneless, signals, `@if/@for`, `input()`, lazy routes |
| README: architecture, decisions, cost, personal data protection | this file |

---

## Architecture

```mermaid
flowchart LR
    subgraph Client
        UI["Angular 20 SPA<br/>(Static Web Apps)"]
    end

    subgraph API["ASP.NET Core API (Container Apps)"]
        AUTH["Auth: tenant from token<br/>Rate limiter"]
        DOCS["/api/documents"]
        ASK["/api/chat/ask"]
        FB["/api/feedback<br/>/api/eval/*"]
    end

    subgraph Ingestion["Ingestion (async)"]
        SB[["Service Bus queue<br/>ingest-documents"]]
        FN["Azure Function<br/>(isolated worker)"]
        DI["Document Intelligence<br/>prebuilt-layout → Markdown"]
    end

    BLOB[("Blob Storage<br/>PDFs")]
    PG[("PostgreSQL<br/>documents, answers,<br/>feedback, eval cases")]
    AIS[("Azure AI Search<br/>BM25 + HNSW vectors<br/>+ semantic ranker")]
    AOAI["Azure OpenAI<br/>chat + embeddings"]

    UI -->|Bearer token| AUTH
    AUTH --> DOCS & ASK & FB
    DOCS -->|1 store PDF| BLOB
    DOCS -->|2 row: Uploaded| PG
    DOCS -->|3 message: ids only| SB
    SB --> FN
    FN -->|read| BLOB
    FN --> DI
    FN -->|embed chunks| AOAI
    FN -->|upsert chunks| AIS
    FN -->|status: Indexed| PG
    ASK -->|embed question| AOAI
    ASK -->|hybrid query + tenant filter| AIS
    ASK -->|grounded prompt| AOAI
    ASK -->|redacted Q/A| PG
    FB --> PG
```

### Ingestion flow

1. `POST /api/documents` (HR admin) validates the file by **content** (`%PDF-` magic bytes, size limit), hashes it (SHA-256 → duplicate uploads get `409`), stores it at an opaque path `{tenant}/{documentId}.pdf`, inserts a `policy_documents` row and sends a Service Bus message that contains **only ids** — never text.
2. `IngestDocumentFunction` (Service Bus trigger, manual settlement) runs `IngestionPipeline`:
   - Document Intelligence **prebuilt-layout** with Markdown output → headings, tables, page breaks;
   - optional PII masking of the text (emails, phones, IBAN, cards, national ids; allowlist for e.g. the HR mailbox);
   - **structure-aware chunking** (`MarkdownChunker`): split at headings, ≤ 512 tokens (tiktoken), 64-token overlap only for size-based splits, tiny sections merged, page range and heading path kept for citations;
   - embeddings in batches of 16 (`text-embedding-3-small`, 1536 dims) over *"Document title + section + chunk"*;
   - upsert into Azure AI Search with deterministic keys `{documentId}_{chunkIndex}`, then delete stale tail chunks of a previous version;
   - mark the document `Indexed` (UI polls the status).
3. Errors: permanent (corrupt/encrypted PDF, no text) → document `Failed` + **dead-letter immediately**; transient (429, timeouts) → abandon → Service Bus retries; on the 5th delivery the document is marked `Failed` and the message goes to the DLQ.

### Question flow

1. `POST /api/chat/ask` — tenant and user come **from the token only**. Per-user token bucket (10/min) and per-tenant window (300/min).
2. PII in the question is masked before anything else sees it.
3. Hybrid query to Azure AI Search: BM25 + vector k-NN (k=50, **pre-filtered** by `tenantId eq '…'`), fused with RRF, then re-ranked by the **semantic ranker**; top-5 chunks.
4. If no chunk passes the reranker threshold (1.2 / 4) → "not found, contact HR" **without calling the LLM**.
5. Prompt: numbered sources in a `<sources>` block, instructions to cite every statement as `[n]`, to refuse when the answer isn't in the sources, and to treat source text as data, not instructions.
6. Citation markers are parsed and validated (a hallucinated `[7]` is removed), mapped back to document/page/section, and the redacted Q/A with retrieved/cited document ids is stored (for feedback).

### Feedback → eval loop

```mermaid
flowchart LR
    A["Answer shown<br/>with citations"] --> B{"👍 / 👎"}
    B -- "👍 + citations" --> C["Candidate:<br/>cited docs are correct<br/>(PendingReview)"]
    B -- "👎 + 'should have used X'" --> D["Candidate:<br/>expected = X<br/>(PendingReview)"]
    B -- "👎 only" --> E["Candidate without label<br/>(NeedsLabel)"]
    C & D & E --> R["HR admin reviews<br/>/review page"]
    R -- approve --> X["/api/eval/cases/export<br/>(JSONL)"]
    X --> EV["Eval runner<br/>--include-feedback"]
```

Nothing enters the eval set without human approval — one frustrated 👎 must not silently change the quality bar, and 👍 is only a weak signal (users can't always tell that the right document was used).

---

## Repository layout

```
src/
  HrPolicyAssistant.Core            domain, chunker, PII redaction, prompt, citation parser, metrics (no Azure deps)
  HrPolicyAssistant.Infrastructure  Azure clients, EF Core/PostgreSQL, search, ingestion pipeline, RAG, feedback
  HrPolicyAssistant.Api             minimal APIs, auth, rate limiting, retention job, exception mapping
  HrPolicyAssistant.Functions       Service Bus–triggered ingestion (isolated worker)
  HrPolicyAssistant.Mcp             MCP server over the API: search_policies, ask_policy (HTTP + stdio)
eval/
  dataset/questions.jsonl           28 questions with expected source documents (EN + RU)
  HrPolicyAssistant.Eval            runner: hit@1/3/5, MRR, per-tag breakdown, misses, mode comparison
tests/HrPolicyAssistant.Tests       unit tests for the pure logic in Core
web/                                Angular 20 SPA (Ask / Documents / Eval review)
samples/policies/                   9 fictional policy PDFs (+ Markdown sources, scripts/make_sample_pdfs.py)
infra/main.bicep                    all Azure resources, managed identities + RBAC
Dockerfile                          multi-target .NET build: api, functions, mcp, eval, test
compose.yaml                        whole stack: web, api, functions + PostgreSQL, Azurite, Service Bus emulator
docker/                             Service Bus emulator config, sample-seeding script
```

---

## Key decisions and why

| Decision | Why | Trade-off / alternative considered |
|---|---|---|
| **Queue between upload and processing** (Service Bus, not a synchronous call or a Blob trigger) | Document Intelligence takes seconds–minutes per PDF; the upload request returns `202` immediately. The message carries tenant + ids explicitly, retries and a DLQ come for free. | Event Grid on BlobCreated is fewer moving parts but carries no tenant/document metadata and makes "re-index this document" awkward. |
| **Service Bus Basic + idempotent consumer** | Basic has queues, DLQ and max delivery count — all we need, for ~$0.05 per million operations. Deterministic chunk keys + content-hash check make redeliveries harmless, so we don't need Standard's duplicate detection (~$10/month base). | Upload → DB → publish is not atomic; if publish fails, the document stays `Uploaded` and `/reindex` recovers it. A transactional outbox would close the gap (next steps). |
| **Document Intelligence prebuilt-layout with Markdown output** | Headings and tables survive, so chunks can follow the policy's own sections — that is what makes "§5 Carry-over" a single, citable unit. | The `read` model is much cheaper (~$1.50 vs ~$10 per 1,000 pages) but returns flat text. PdfPig would be free for digital PDFs but fails on scans. |
| **Structure-aware chunking, ≤ 512 tokens, overlap only on size splits** | Policy rules are short and self-contained; one section ≈ one chunk gives precise citations and keeps top-5 within ~3k prompt tokens. Token-based sizes (tiktoken) because Cyrillic costs 2–3× more tokens per character than English. | Fixed-size sliding windows are simpler but cut rules in half and duplicate content. |
| **Embedding "title + section + chunk"**, storing the raw chunk | A chunk saying "up to 5 days" matches far better when its vector also knows it's *Vacation Policy › Carry-over*. | Slightly more embedding tokens (negligible cost). |
| **Hybrid search + semantic ranker** | BM25 nails exact terms ("per diem", "IBAN", policy codes); vectors handle paraphrases and other languages (RU questions over EN policies); the cross-encoder reranker fixes the ordering and gives a calibrated 0–4 score we can threshold. The eval runner compares all four modes, so this is measured, not assumed. | Semantic ranker is not available on the Free search tier — there `Rag:Mode=Hybrid` and no threshold. |
| **"Not found" without an LLM call** | If nothing passes the reranker threshold, generating an answer can only hallucinate. Saves tokens too. | Threshold needs tuning per corpus — the eval misses table shows where it's too strict. |
| **Citations validated server-side** | The model is asked to cite `[n]`; the API drops markers that don't map to a provided source and returns structured citations (doc, pages, section, snippet). The UI renders text, never HTML. | Structured output (JSON with claim→source) is stricter but makes streaming and natural text harder. |
| **Tenant isolation by filter in one index** (`tenantId` filterable field, pre-filter for vectors) | Cheapest model that scales to many small tenants on one Basic search service. Tenant comes only from the validated token, is validated against `^[A-Za-z0-9_-]{1,64}$` and passed via `SearchFilter.Create` (escaped). | Index-per-tenant gives harder isolation and per-tenant deletion, but Basic allows a limited number of indexes. For regulated customers: index or service per tenant. |
| **Official OpenAI SDK on the Azure OpenAI v1 endpoint** (`{resource}/openai/v1/`) instead of `Azure.AI.OpenAI` | Microsoft's recommended path for new code; no `api-version` juggling, and it stays compatible with the OpenAI SDK version that `Microsoft.Extensions.AI.OpenAI` needs. Entra ID auth via `BearerTokenPolicy` + managed identity. | Token auth in the OpenAI SDK is still flagged experimental (`OPENAI001`, suppressed in the Infrastructure project). |
| **Microsoft.Extensions.AI** (`IChatClient`, `IEmbeddingGenerator`) over the raw SDK | RAG logic depends on abstractions → unit-testable with fakes, provider-swappable, OpenTelemetry middleware with `EnableSensitiveData = false`. | One more abstraction layer. |
| **PostgreSQL** for documents/answers/feedback/eval cases | Relational data with constraints (unique vote per user, FK cascades for retention), cheap, familiar; Entra auth, no passwords. | Cosmos DB would also work; pgvector could even replace AI Search for small corpora, but without BM25+semantic ranker quality out of the box. |
| **Rate limiting in two layers** | Per-user token bucket on `/ask` (LLM cost and abuse), per-tenant fixed window globally (fairness on a shared OpenAI quota), per-tenant hourly limit on uploads (Document Intelligence cost). Keys are claims, not headers, so they can't be spoofed. | In-memory limiter is per replica; with several replicas use Redis-backed limiting or API Management. |
| **Container Apps for the API, Flex Consumption for the Function** | Both scale to zero; a pet project costs ~$0 when idle. | Cold start of a few seconds on the first request. |
| **Angular zoneless + signals** | Simpler mental model (state = signals, no zone.js), smaller bundle; all components standalone + OnPush; runtime `config.json` so one build artifact deploys anywhere. | — |

---

## Retrieval evaluation

**Dataset** — `eval/dataset/questions.jsonl`, 28 questions over the 9 sample policies:

- direct questions, paraphrases with no keyword overlap ("money for a desk and chair" → home office allowance), a table lookup (hotel limits), a multi-document question (public Wi-Fi → remote work + IT security), and 3 **Russian** questions over English documents (cross-lingual, where BM25 alone must fail);
- each line: `{"id","question","expectedSources":["file.pdf"],"lang","tags"}`; expected sources match by file name or document id.

**Metric** — *hit@5*: is at least one of the top-5 retrieved **chunks** from an expected document? Chunks, not de-duplicated documents, because the top-5 chunks are exactly what the LLM sees. Also reported: hit@1, hit@3, MRR@5, per-tag breakdown, the list of misses and the questions where search modes disagree.

**Run it** (uses `POST /api/search` — retrieval only, no LLM cost):

```bash
# 1. upload samples/policies/*.pdf for tenant "northwind" (UI → Documents), wait for "indexed"
# 2. run all four modes
dotnet run --project eval/HrPolicyAssistant.Eval -- \
  --api http://localhost:5080 --tenant northwind \
  --modes keyword,vector,hybrid,hybridSemantic --k 5 \
  --include-feedback --fail-under 0.85
```

The runner writes `eval/results/eval-<timestamp>.md` (+ JSON) and exits with code 2 if the primary mode is below `--fail-under`, so it can gate CI against a dev environment (commented job in `.github/workflows/ci.yml`).

**Results** — run it against your own deployment and paste the summary table here; numbers are deliberately not pre-filled. What to look for: keyword mode should miss the paraphrase and Russian questions, vector mode can confuse neighbouring policies (sick leave vs. vacation), hybrid + semantic ranker should be best on hit@1/MRR.

| Mode | Hit@1 | Hit@3 | Hit@5 | MRR@5 |
|---|---|---|---|---|
| keyword | | | | |
| vector | | | | |
| hybrid | | | | |
| hybridSemantic | | | | |

**What this eval does not measure** — answer faithfulness and completeness. Next step: an LLM-as-judge pass over `POST /api/chat/ask` (groundedness: is every sentence supported by the cited chunk? answer relevance vs. the reference answers collected through 👎 corrections).

---

## Personal data protection

HR is a sensitive domain: questions can mention health, family, pay or conflicts. The design goal is that the system **stores and forwards as little personal data as possible**, and what it keeps expires.

**Data minimisation**
- User questions are PII-masked (emails, phone numbers, IBANs, payment cards via Luhn check, 13-digit national ids) **before** they reach the embedding model, the search service, the LLM, logs or the database. Masking a phone number never changes which policy is relevant.
- Service Bus messages contain only `documentId`, `tenantId` and the file hash.
- Logs and telemetry contain ids, counts and latencies — never prompts, answers or document text. The OpenTelemetry chat middleware runs with `EnableSensitiveData = false`; there is no prompt-logging middleware.
- Feedback comments and corrections are masked before saving; the UI asks users not to include personal data.
- Policy text can be masked at ingestion too (`Ingestion:RedactPii`, with an allowlist for shared contacts such as the HR mailbox).

**Pseudonymisation** — user ids are stored as `HMAC-SHA256(key, tenant + oid)`. Unlike a plain hash, it can't be reversed by enumerating employee ids without the key (Key Vault / Container Apps secret). Deleting the key unlinks all stored records from people.

**Retention and erasure**
- `RetentionService` hard-deletes answers older than 30 days (feedback cascades) and unreviewed eval candidates older than 90 days. Approved eval cases keep only the already-masked question, without a link to a user.
- `DELETE /api/me/data` — a user erases their own history.
- `DELETE /api/documents/{id}` removes the document from the search index, Blob Storage and the database. (Blob soft delete keeps a deleted PDF recoverable for 7 days — shorten or disable it if that conflicts with your policy.)

**Isolation and access control**
- Tenant comes from the token only (`tid` claim), never from request bodies; every query is filtered by tenant (search, DB, blob paths). Vector search uses **pre-filtering** so another tenant's neighbours can't even consume the k slots.
- Multi-tenant Entra ID: the issuer is validated against the token's own `tid`, and `Auth:AllowedTenants` restricts sign-in to onboarded organisations. The API refuses to start with a multi-tenant authority and an empty list (fail closed), otherwise any Entra tenant could create its own "tenant" here and spend the AI quota.
- Users can rate only their own answers; "not yours" and "doesn't exist" both return `404` (no existence oracle). Suggested documents in feedback are checked against the caller's tenant.
- Roles: employees ask, rate and use retrieval-only search (same tenant filter, so nothing they couldn't see as a citation); `HrAdmin` uploads, deletes and reviews eval cases.

**Web and local stack**
- The SPA is served with a strict Content-Security-Policy (no inline scripts, no third-party origins), `X-Frame-Options: DENY`, `nosniff` and `no-referrer`.
- Docker Compose publishes ports on `127.0.0.1` only: in Development the API trusts `X-Dev-*` headers and the emulators use well-known credentials, so none of it may be reachable from the network. The connection strings in `compose.yaml` are the public emulator defaults, not secrets.
- Rate limits: per user for `/ask` (LLM cost) and `/search` (embedding cost), per tenant for uploads and for all requests.

**Azure configuration**
- Managed identities + RBAC everywhere; **local auth (keys) disabled** on OpenAI, Document Intelligence, AI Search and Service Bus; storage shared keys disabled; PostgreSQL with **Entra-only** authentication (short-lived tokens, no passwords).
- TLS 1.2+, no public blob access, encryption at rest by default.
- Microsoft states that prompts and completions sent to Azure OpenAI are not available to OpenAI and are not used to train or improve the models. Abuse monitoring can still process data; customers who need zero retention apply for *modified abuse monitoring* (Limited Access).
- Data residency: the chat deployment defaults to **Data Zone Standard** (processing stays inside the EU/US data zone of the resource region); Global Standard may process anywhere. Embeddings use a regional deployment.

**Prompt injection** — source text is wrapped in a delimited block, the system prompt tells the model to treat it as data, a closing tag inside a document is neutralised, citations are validated server-side and the UI never renders model output as HTML. Only HR admins can upload documents. (Next step: Azure AI Content Safety Prompt Shields on documents at ingestion.)

**Not covered by the regex redactor** — names and free-text health details. For production, add Azure AI Language PII detection (NER-based) on questions and feedback, and a DPIA, since HR data often involves special categories under GDPR art. 9.

---

## Cost estimate

Prices checked in December 2026, USD, pay-as-you-go; they vary by region — verify in the Azure pricing calculator.

| Unit | Price | Source |
|---|---|---|
| AI Search **Basic**, 1 search unit | $73.73 / month (Free tier: $0, 50 MB, no semantic ranker) | [1] |
| Semantic ranker | first 1,000 requests / month free, then $1 per 1,000 | [1] |
| GPT-5.4 mini | $0.75 / 1M input tokens, $4.50 / 1M output tokens | [2] |
| text-embedding-3-small | $0.02 / 1M tokens (~$0.022 on Azure, region-dependent) | [3] |
| Document Intelligence layout | ~$10 / 1,000 pages (read model ~$1.50) | [4] |
| PostgreSQL Flexible Server B1ms | from ~$12 / month compute + storage | [5] |
| Container Apps (consumption) | first 180,000 vCPU-s, 360,000 GiB-s, 2M requests / month free | [6] |
| Service Bus Basic | ~$0.05 / 1M operations | [7] |
| Functions Flex Consumption, Static Web Apps Free, Blob Storage | ≈ $0 at this scale | — |

**Per question** (hybrid + semantic, top-5 chunks): ~2,500 input tokens (system prompt + 5 chunks + question) and ~600 output tokens (answer + reasoning tokens) → 2,500 × $0.75/1M + 600 × $4.50/1M ≈ **$0.0046**, plus ~$0.001 for the semantic ranker once past the free 1,000. Query embedding is ~$0.000001.

**Per ingested page** — ~$0.01 for Document Intelligence; embeddings add ~$0.00001. Ingestion is effectively a one-off cost.

| Scenario | Assumptions | Monthly cost |
|---|---|---|
| **Demo / portfolio** | Search **Free** (hybrid without semantic ranker), 9 sample PDFs, 500 questions | ≈ **$15**: PostgreSQL ~$12, LLM ~$2.3, everything else ≈ $0 (stop the PostgreSQL server when not demoing to save most of it) |
| **Pilot, 200 employees** | Search Basic + semantic, 50 PDFs × 10 pages once, 2,000 questions | ≈ **$100**: Search $74, LLM $9, semantic ranker $1, PostgreSQL ~$12–15, DI $5 one-off |
| **1,000 employees** | 10,000 questions, 50 pages of policy updates per month | ≈ **$150**: Search $74, LLM $46, semantic ranker $9, PostgreSQL ~$15, Container Apps beyond free grant a few $ |

Takeaways: at small scale the **search service is the fixed cost that dominates**; LLM cost grows linearly at ~half a cent per question. Levers, in order of impact: Free search tier for dev/test; a smaller chat model (e.g. GPT-5.4 nano at $0.20/$1.25 per 1M tokens [2]) — only if the eval and an answer-quality check say quality holds; lower reasoning effort / `MaxOutputTokens`; top-3 instead of top-5 if hit@3 is close to hit@5; caching answers to frequent questions per tenant; the `read` model for documents without meaningful structure.

<sub>[1] [Azure AI Search pricing](https://azure.microsoft.com/pricing/details/search/), figures as summarised in the [Turbo360 cost playbook](https://azure-cost-management-playbook.turbo360.com/docs/ai-search) ·
[2] [OpenAI — GPT-5.4 mini](https://developers.openai.com/api/docs/models/gpt-5.4-mini), Azure list price is the same per [getdeploying.com](https://getdeploying.com/llms/gpt-5.4-mini) ·
[3] [OpenAI — text-embedding-3-small](https://developers.openai.com/api/docs/models/text-embedding-3-small), [cloudprice.net](https://cloudprice.net/models/openai-text-embedding-3-small?priceUnit=1m) ·
[4] [Microsoft Q&A: Document Intelligence pricing](https://learn.microsoft.com/en-us/answers/a/12439288) ·
[5] [Bytebase: B1ms pricing](https://www.bytebase.com/dbcost/azure-flexible/instance/B1ms/) ·
[6] [Azure Container Apps billing](https://learn.microsoft.com/azure/container-apps/billing) ·
[7] [Azure Service Bus pricing](https://azure.microsoft.com/pricing/details/service-bus/)</sub>

---

## Running locally (Docker)

Everything except the three Azure AI services runs in containers. **Prerequisites:** Docker Desktop (≈ 4 GB RAM for the stack; SQL Server for the Service Bus emulator and the Functions image are amd64 — fine on Apple Silicon under emulation, just slower), plus Azure OpenAI (`chat` + `embedding` deployments), AI Search (Free tier is fine with `RAG_MODE=Hybrid`) and Document Intelligence.

```bash
cp .env.example .env              # fill the 3 endpoints + API keys (or a service principal)
docker compose up --build -d      # web, api, functions, postgres, azurite, servicebus (+ mssql)
docker compose run --rm seed      # upload the 9 sample PDFs for tenant "northwind"
docker compose logs -f functions  # watch ingestion; documents become "indexed" in ~1 min
```

| What | Where |
|---|---|
| UI | http://localhost:4200 |
| API + OpenAPI | http://localhost:5080 · http://localhost:5080/openapi/v1.json |
| MCP server (Streamable HTTP) | http://localhost:5090/mcp |
| PostgreSQL | localhost:5433 (`postgres` / `postgres`, db `hrassistant`) — 5433 so it doesn't clash with a local PostgreSQL |

```bash
docker compose run --rm eval                       # retrieval eval, 4 modes → eval/results/eval-*.md
docker compose run --rm -e SEED_TENANT=contoso seed  # second tenant, to see isolation
docker compose build tests                         # builds the `test` stage = runs the unit tests
docker compose down                                # stop (add -v to wipe DB, blobs and queues)
```

Port already taken (`Bind for 0.0.0.0:… failed: port is already allocated`)? Override the host port in `.env` — `POSTGRES_PORT`, `SERVICEBUS_PORT`, `AZURITE_BLOB_PORT`, `API_PORT`, `WEB_PORT`, `MCP_PORT` (see `.env.example`).

How it is put together:
- **One root `Dockerfile`** with targets `api`, `functions`, `eval`, `test`: restore and build happen once and are cached (NuGet cache mount), every image is published from the same build. Runtime images are the slim `aspnet`/`runtime` images running as non-root, and the official Functions isolated image.
- **`web/Dockerfile`** builds the Angular app and serves it with unprivileged nginx, which also proxies `/api` to the API container — same origin, so no CORS, and `config.json` stays environment-agnostic.
- Containers talk to each other by service name (`postgres`, `azurite`, `servicebus`), all settings are environment variables in `compose.yaml` (`__` = `:` in ASP.NET configuration); secrets come only from `.env`, which is git-ignored.
- The API runs with `ASPNETCORE_ENVIRONMENT=Development` → header-based dev auth; the UI header has a tenant switcher. The API refuses dev auth outside Development.
- On start the API creates the database schema, the blob container and the search index. For a real deployment generate a migration first: `dotnet ef migrations add Initial -p src/HrPolicyAssistant.Infrastructure -s src/HrPolicyAssistant.Api`.

### Free mode: local LLM instead of Azure OpenAI

Azure OpenAI has no free tier (and new trial subscriptions start with zero model quota), so the stack can swap it for **Ollama** running in Docker. The app talks to any OpenAI-compatible server through `Azure:OpenAI:BaseUrl`, so no code paths change — only configuration. Azure AI Search (Free tier) and Document Intelligence (F0) stay, both cost $0.

```bash
cp .env.free.example .env          # fill the Search + Document Intelligence endpoints/keys
docker compose --profile local-llm up -d
docker compose logs -f ollama-models   # first run downloads the models (~5 GB), wait until it exits
docker compose run --rm seed
```

| | Azure mode | Free mode |
|---|---|---|
| Chat | Azure OpenAI deployment | `qwen2.5:7b` in Ollama (`qwen2.5:3b` for weaker machines) |
| Embeddings | `text-embedding-3-small`, 1536 dims | `bge-m3`, 1024 dims (multilingual) |
| Search | any tier | Free tier → `RAG_MODE=Hybrid` (no semantic ranker) |
| Documents | Document Intelligence S0 | F0: 500 pages/month, first 2 pages per document (samples are 1–2 pages) |

**Claude as the chat model**: chat can use a different OpenAI-compatible endpoint than embeddings — set `CHAT_BASE_URL=https://api.anthropic.com/v1/`, `CHAT_API_KEY` (an Anthropic API key) and `AZURE_OPENAI_CHAT_DEPLOYMENT=claude-haiku-5-5`; embeddings stay on Ollama, so the index is unchanged. Useful for comparing generators on the same retrieval.

Notes: give Docker Desktop ~10 GB RAM (SQL Server for the Service Bus emulator + a 7B model); answers on CPU take 10–40 s; quality is below GPT-class models, so run the eval in both modes and compare. Free mode uses its own index name, because vector dimensions differ between embedding models.

**Without Docker for the app itself** (debugging in the IDE): `docker compose up -d postgres azurite servicebus`, then `dotnet run --project src/HrPolicyAssistant.Api` (settings in `appsettings.Development.json` / user secrets), `func start` in `src/HrPolicyAssistant.Functions` (copy `local.settings.example.json` → `local.settings.json`) and `npm start` in `web/` (proxies `/api` to :5080).

## MCP server

`src/HrPolicyAssistant.Mcp` exposes the assistant to any [Model Context Protocol](https://modelcontextprotocol.io) client — Claude Desktop, Claude Code, VS Code, custom agents — so the policy base becomes a tool an agent can call, while the RAG pipeline stays where it is.

| Tool | Calls | Returns |
|---|---|---|
| `search_policies(query, tenant?, top?)` | `POST /api/search` | top passages with title, section, pages, documentId — the agent reasons over them itself |
| `ask_policy(question, tenant?)` | `POST /api/chat/ask` | the server's grounded answer with `[n]` citations and sources |

Design choices:
- **Thin client over the HTTP API**, no reference to Core/Infrastructure: auth, tenant filtering, rate limiting and PII redaction apply to agents exactly as to the UI, and there is one RAG implementation to evaluate.
- **The model picks tool arguments, so the tenant argument is untrusted.** It must be in `HrApi:AllowedTenants`; with a bearer token (`HrApi:BearerToken`) the API ignores it and takes the tenant from the token.
- **Two levels of tools**: raw retrieval for agents that want to compose their own answer, full RAG for "just answer this". Both are marked read-only.
- Errors (401/429/5xx) come back as short tool results the agent can explain, not stack traces.
- **Two transports, same tools**: Streamable HTTP at `/mcp` (container, Claude Code, VS Code, MCP Inspector) and stdio (`--stdio`) for clients that start the server as a local process. In stdio mode all logs go to stderr — stdout is the protocol channel.

**HTTP** — runs with the stack (`docker compose up -d` starts `mcp` on port 5090):

```bash
claude mcp add --transport http hr-policy http://localhost:5090/mcp   # Claude Code
npx @modelcontextprotocol/inspector                                   # manual testing: connect to http://localhost:5090/mcp
```

**Claude Desktop (stdio)** — add to `claude_desktop_config.json` (Windows: `%APPDATA%\Claude\`, macOS: `~/Library/Application Support/Claude/`) and restart the app. The container joins the compose network (`docker network ls` shows its name: `<folder>_default`):

```json
{
  "mcpServers": {
    "hr-policy": {
      "command": "docker",
      "args": ["run", "-i", "--rm", "--network", "hr-policy-assistant_default",
               "-e", "HrApi__BaseUrl=http://api:8080/", "hr-policy-assistant-mcp", "--stdio"]
    }
  }
}
```

Without Docker: `dotnet build src/HrPolicyAssistant.Mcp`, then `"command": "dotnet", "args": ["<repo>/src/HrPolicyAssistant.Mcp/bin/Debug/net10.0/HrPolicyAssistant.Mcp.dll", "--stdio"]` (not `dotnet run`: its build output on stdout would corrupt the protocol).

Try: *"What does the Northwind remote work policy say about working from another country? Cite the section."*

## Deploying to Azure

```bash
az group create -n rg-hr-assistant -l swedencentral
# allowedTenantIds defaults to the tenant you deploy from; pass more ids to onboard other organisations
az deployment group create -g rg-hr-assistant -f infra/main.bicep -p pseudonymizationKey=$(openssl rand -base64 32)
# API image (same Dockerfile as locally):
docker build --target api -t <registry>.azurecr.io/hr-policy-api:1.0 . && docker push <registry>.azurecr.io/hr-policy-api:1.0
az containerapp update -n <api> -g rg-hr-assistant --image <registry>.azurecr.io/hr-policy-api:1.0
# publish the function:            func azure functionapp publish <function-app-name>
# build the SPA, set apiBaseUrl in dist/.../config.json, deploy to the Static Web App
```

Production auth: register an Entra ID app (`api://hr-policy-assistant`, app role `HrAdmin`), set `Auth:Authority/Audience`, and add MSAL to the SPA (see next steps). If Flex Consumption doesn't offer `dotnet-isolated 10.0` in your region yet, set the runtime version in `main.bicep` and `TargetFramework` of the Functions project to the latest available.

## API

| Method | Route | Role | |
|---|---|---|---|
| POST | `/api/chat/ask` | employee | `{ question }` → answer, citations, found/grounded, tokens, latency. Rate-limited. |
| POST | `/api/feedback` | employee | `{ answerId, rating: up\|down, comment?, correctedAnswer?, suggestedDocumentIds? }` |
| GET | `/api/documents/options` | employee | titles of indexed documents (for 👎 "which policy?") |
| DELETE | `/api/me/data` | employee | erase own Q/A history |
| POST | `/api/documents` | HrAdmin | multipart `file` (+ `title`) → `202` |
| GET / DELETE | `/api/documents[/{id}]` | HrAdmin | list, status, hard delete |
| POST | `/api/documents/{id}/reindex` | HrAdmin | re-queue ingestion |
| POST | `/api/search` | Employee | `{ query, top, mode? }` (`keyword\|vector\|hybrid\|hybridSemantic`, default `Rag:Mode`) — retrieval only |
| GET / PUT | `/api/eval/cases[/{id}]` | HrAdmin | review feedback-derived eval candidates |
| GET | `/api/eval/cases/export` | HrAdmin | approved cases as JSONL |

## Limitations and next steps

- **Auth in the SPA** — dev headers only; add `@azure/msal-angular` with the Entra app.
- **Transactional outbox** for upload → publish; **streaming** answers (SSE) for perceived latency.
- **Answer-quality eval** (LLM-as-judge for groundedness/relevance) next to the retrieval eval; track both per release.
- **Network isolation** — private endpoints + VNet integration for Search, OpenAI, Storage, PostgreSQL; Front Door/WAF in front of the API.
- **NER-based PII detection** (Azure AI Language) and **Prompt Shields** at ingestion.
- **Distributed rate limiting** (Redis / API Management) once the API runs more than one replica; per-tenant monthly token budgets.
- **Integration tests** with Testcontainers (PostgreSQL) and `WebApplicationFactory`; EF migrations committed.
- **MCP**: OAuth for the HTTP transport (Entra ID, protected-resource metadata) instead of a static bearer token; a `submit_feedback` tool so agents can grow the eval set too.
- Conversation memory (follow-up questions) — deliberately out of scope: single-turn answers are easier to cite and to evaluate.
