# Architecture patterns for a whole-system task agent on a large .NET business app, using local LLMs only (as of 2026-12-11)

Scope: patterns, frameworks and trade-offs for growing an AI layer from about 31 plan, confirm and run "acts" (IPageAction) to cover the whole system. The app is .NET 8 MVC with SQL Server. The model must be local and small (currently Qwen3-4B).

Method note: I ran about 17 searches and fetches. Primary sources: Microsoft DevBlogs and Learn, the MCP blog and spec, Anthropic engineering posts, arXiv, vLLM docs. Some benchmark numbers come from secondary leaderboard mirrors, and each one is flagged where it appears.

---

## 1. Tool or function calling, structured output, or intent classification with slot filling: which works for small local models at scale?

### Takeaway
A 4B model reliably does one thing well: pick one function from a short list and fill its arguments in a single turn (about 76–88% on BFCL single-turn categories). It is poor at multi-turn, agentic chains (about 22%). Treat the model as a classifier and slot filler over a small, retrieved candidate set. Force syntactically valid output with constrained decoding. Keep multi-step sequencing in deterministic code, not in a free ReAct loop.

### Cited Findings
- Qwen3-4B-Instruct-2507 on BFCL-V4 (sampled May 2026): Overall 35.7%, Non-Live AST 87.9%, Live 76.4%, Multi-Turn 22.1%, Memory 17.6%, Web Search 3.0%, Relevance Detection 87.5%, Irrelevance Detection 84.9% — [benchmarklist.com (leaderboard mirror; the page itself says "identity not reviewed")](https://benchmarklist.com/models/qwen3-4b-instruct-2507/)
- BFCL v3 multi-turn breakdown for the same model: Base 26.5%, Miss Function 21.0%, Miss Parameter 15.5%, Long Context 25.5%. Prompt mode (no native FC) scores slightly lower (20.5%) than FC mode (22.1%) — [benchmarklist.com](https://benchmarklist.com/models/qwen3-4b-instruct-2507/); [benchmarklist BFCL v3 multiturn](https://benchmarklist.com/benchmarks/bfcl_v3_multiturn/)
- Scores move with the parser (e.g., hermes for Qwen3) and with FC versus prompt mode, so only compare figures from like-for-like setups — [EngGPT2 benchmarking paper, arXiv 2605.07731](https://arxiv.org/pdf/2605.07731)
- vLLM: `tool_choice="required"` and named function calling use structured outputs (constrained decoding), and this works with any supported model. The docs warn: "You are guaranteed a validly-parsable function call - not a high-quality one." With `tool_choice="auto"`, constraints apply only when a tool sets `strict: true` — [vLLM Tool Calling docs](https://docs.vllm.ai/features/tool_calling.html)
- For Qwen3 on vLLM: `--enable-auto-tool-choice --tool-call-parser hermes`, plus `--reasoning-parser qwen3` from vLLM 0.9.0 — [Qwen docs: vLLM deployment](https://qwen.readthedocs.io/en/stable/deployment/vllm.html)
- JSON-schema structured output on vLLM goes through `extra_body={"structured_outputs": {"json": schema}}`. A reported pitfall: `VLLM_ENFORCE_STRICT_TOOL_CALLING=false` silently turns off constrained decoding — [vLLM forum](https://discuss.vllm.ai/t/how-to-get-structured-outputs-in-vllm/2142); [NVIDIA forum report](https://forums.developer.nvidia.com/t/the-latest-community-version-appears-to-be-buggy/373401) (community sources)
- "Less is More" (DATE 2025): giving edge-device LLMs fewer tools improves function-calling success, execution time and power use. The model first says what tools it needs, then similarity search maps that to real tools — [arXiv 2411.15399](https://arxiv.org/html/2411.15399v1)
- Small language models for function calling have been studied empirically ("Small Models, Big Tasks") and are judged viable on edge devices because they are fast and cheap — [arXiv 2504.19277](https://arxiv.org/html/2504.19277v1)
- Anthropic: "Routing" (classify the input, then send it to a specialized follow-up prompt or handler) and "prompt chaining" with programmatic checks between steps are the recommended simple workflows. Add complexity only when it measurably helps — [Anthropic, Building effective agents](https://www.anthropic.com/engineering/building-effective-agents)

### Inferences
- Recommended hybrid for a 4B model: (1) retrieval narrows to the top-k (about 5–10) acts; (2) the model picks one act, or "none" or "ask", and fills its slots, either through native FC with `tool_choice=required` or a JSON-schema structured output whose `act` field is an enum of the k candidates. Constrained decoding makes the output always parse. Correctness comes from server-side validation plus the confirm step. (3) Deterministic code runs the plan. The fairly high irrelevance-detection score (about 85%) suggests the model can be trusted to say "none of these fits" if that option is offered explicitly.
- Intent classification with slot filling is not a separate technology from tool calling. It is the same thing with k small and a "none/clarify" option. The main lever is k, not the API format.
- Do not use a free multi-turn ReAct loop on a 4B model. Multi-turn accuracy of about 22% means a 3-step chain fails most of the time. Multi-step tasks should be deterministic macros, or a plan the model emits once as a whole (a list of act calls) that code validates and runs.
- Thinking mode (Qwen3 reasoning) probably helps slot filling but adds latency. Benchmark both modes on your own eval set.

### Gaps
- I found no published head-to-head of "native FC vs JSON-schema intent+slots" for Qwen3-4B specifically, and no Arabic-language function-calling benchmark. The owner should build an internal eval of about 300–500 Arabic and English utterances mapped to the expected act and slots.
- BFCL figures come from a mirror, not from gorilla.cs.berkeley.edu directly. Re-verify before quoting them externally.

---

## 2. Exposing hundreds or thousands of operations: tool retrieval, hierarchical routing, per-module toolsets, tool limits, description quality

### Takeaway
Every source agrees that tool-selection accuracy falls as the number of tools in the prompt grows, and that the fix is retrieval or deferred loading: show the model only a handful of relevant tools per turn. For a small model, keep the visible set very small (a few to about 10). Retrieve hierarchically (module, then act), and invest heavily in names, descriptions and examples.

### Cited Findings
- Anthropic docs: Claude's tool selection "degrades once you exceed 30–50 available tools". The Tool Search Tool (regex/BM25 or custom embeddings; tools marked `defer_loading: true`) keeps selection accurate "across thousands of tools". Keep the 3–5 most-used tools always loaded — [Claude docs: Tool search tool](https://platform.claude.com/docs/en/agents-and-tools/tool-use/tool-search-tool)
- Anthropic's internal MCP evals with Tool Search: Opus 4 went from 49% to 74%, Opus 4.5 from 79.5% to 88.1%. Context use fell from about 77K to about 8.7K tokens (−85%). A 58-tool, five-server setup took about 55K tokens before any conversation — [Anthropic engineering: Advanced tool use](https://anthropic.com/engineering/advanced-tool-use)
- The same post: "Tool Use Examples" (1–5 realistic `input_examples` per tool) raised accuracy on complex parameters from 72% to 90%. It also recommends system-prompt guidance that describes the tool categories, and clear names and descriptions, since search matches on them — [Anthropic engineering: Advanced tool use](https://anthropic.com/engineering/advanced-tool-use)
- RAG-MCP (Gan & Sun, 2025): semantic retrieval over a tool index before prompting cut prompt tokens by more than 50% and raised tool-selection accuracy from 13.62% to 43.13% — [arXiv 2505.03275](https://arxiv.org/abs/2505.03275). Caveat: an independent reimplementation found RAG-MCP mainly saves tokens and latency, with no accuracy gain on its tests — [memoverflow/rag-mcp](https://github.com/memoverflow/rag-mcp). A secondary overview cites a baseline drop from about 85% (5 tools) to about 45% (20 tools), but I could not check that against the paper — [alphaXiv overview](https://www.alphaxiv.org/overview/2505.03275v1)
- Red Hat frames "Tool RAG" (retrieving tools like documents) as the scaling pattern for agents with large tool catalogs — [Red Hat Emerging Tech: Tool RAG](https://next.redhat.com/2025/11/26/tool-rag-the-next-breakthrough-in-scalable-ai-agents/)
- "Less is More": the model first describes the tools it needs, then similarity search maps that to real tools, with a controller choosing the search level (a hierarchical idea) — [arXiv 2411.15399](https://arxiv.org/html/2411.15399v1)
- Earlier research lineage, from paper abstracts (not re-fetched this session): ToolLLM (16k+ RapidAPI APIs, a neural API retriever, DFSDT search) — [arXiv 2307.16789](https://arxiv.org/abs/2307.16789). Gorilla (retriever-aware fine-tuning cuts API hallucination; APIBench) — [arXiv 2305.15334](https://arxiv.org/abs/2305.15334). AnyTool (hierarchical retriever over about 16k APIs, organized meta-agent, then category, then tool, with self-reflection) — [arXiv 2402.04253](https://arxiv.org/abs/2402.04253)
- Anthropic ACI advice: write tool descriptions "as a good docstring for a junior developer" with example usage, edge cases, input requirements and the boundaries between similar tools. Mistake-proof the arguments ("poka-yoke") — [Building effective agents](https://www.anthropic.com/engineering/building-effective-agents)
- MCP 2026-07-28 adds `ttlMs`/`cacheScope` on list results, so large `tools/list` results can be cached and marked user-specific or shared — [MCP blog: 2026-07-28 RC](https://blog.modelcontextprotocol.io/posts/2026-07-28-release-candidate/)

### Inferences
- Proposed catalog design for this app: one registry entry per act with `name` (verb_noun, stable), bilingual description (AR Fusha + EN), synonyms and Arabic keyword variants (strip the «ال» article on both sides, per existing house lessons), 3–5 example utterances, module, required permission, risk level (read, draft, write, irreversible) and a slot schema.
- Retrieval: hybrid BM25 plus a local multilingual embedding model over descriptions and example utterances. Filter by the user's permissions before ranking, so the model never sees acts the user cannot run (this also saves tokens). Boost acts that belong to the current screen's module (a "toolset per screen" prior). Then show the top-5 to 10 to the model.
- Two-level routing (module classifier, then act retrieval) suits roughly 15 modules × dozens of acts. AnyTool and the controller in "Less is More" support this approach.
- Since the published thresholds (30–50 tools) come from frontier models, assume a 4B model degrades much earlier, and test k=5, 10 and 20 on the internal eval set.
- Description quality is the main ongoing cost. Utterance examples per act should come from real logs (with the AI-layer telemetry), and the retrieval index should be re-scored after each new act.

### Gaps
- I found no published tool-count-versus-accuracy curve for 3–8B local models. It has to be measured internally.
- I did not fetch the full ToolLLM, Gorilla or AnyTool PDFs this session. The figures above come from their well-known abstracts.

---

## 3. MCP: spec status late 2026, C# SDK, authorization, whether to expose the app as an MCP server; Agent Skills (SKILL.md)

### Takeaway
MCP is now a stable, widely adopted protocol. The current revision is 2026-07-28: stateless, with Tasks moved to an extension, MCP Apps for UI, and hardened OAuth. The official C# SDK reached v1.0 in March 2026 with ASP.NET Core hosting. Exposing the app as an MCP server is a useful outer boundary, but in-process acts behind one registry are simpler for the built-in assistant. Agent Skills is an open standard (Dec 2025) built on progressive disclosure, which fits a small context window well.

### Cited Findings
- 2025-11-25 spec: experimental Tasks (durable requests, polling), Authorization Extensions, default scopes, support for both RFC 8414 and OIDC Discovery, URL-mode elicitation (send the user to a browser for sensitive steps) — [MCP changelog 2025-11-25](https://modelcontextprotocol.io/specification/2025-11-25/changelog); [WorkOS summary](https://workos.com/blog/mcp-2025-11-25-spec-update)
- 2026-07-28 revision (RC locked 2026-05-21, final 2026-07-28, breaking): the initialize handshake and `Mcp-Session-Id` are removed (stateless, so any instance serves any request). `server/discover` added. Multi Round-Trip Requests (`input_required`) replace held SSE streams. `Mcp-Method`/`Mcp-Name` headers allow gateway routing. Tasks moved to an official extension (`tasks/get|update|cancel`; `tasks/list` removed). MCP Apps (sandboxed HTML UIs declared by tools). Full JSON Schema 2020-12 for input and output schemas. Clients must validate `iss` (RFC 9207). Roots, Sampling and Logging deprecated — [MCP blog: 2026-07-28 release candidate](https://blog.modelcontextprotocol.io/posts/2026-07-28-release-candidate/)
- Official MCP C# SDK v1.0 (2026-03-05): full 2025-11-25 support. ASP.NET Core hosting with `AddMcpServer().WithHttpTransport()`. Auth through JWT bearer. Protected Resource Metadata, incremental scope consent, Client ID Metadata Documents preferred over Dynamic Client Registration. Experimental Tasks. URL elicitation. Integration with Microsoft.Extensions.AI — [.NET Blog: v1.0 of the official MCP C# SDK](https://devblogs.microsoft.com/dotnet/release-v10-of-the-official-mcp-csharp-sdk/)
- Agent Skills: released by Anthropic as an open standard on 2025-12-18. A skill is a folder with a required SKILL.md (metadata plus instructions) and optional `scripts/` and `references/`. Three-stage progressive disclosure: only name and description at startup (about 30–50 tokens per skill, per secondary sources), the full body on trigger, references on demand. Keep SKILL.md under 500 lines / 5,000 tokens. Adopted by Claude Code, GitHub Copilot, Cursor, Codex, Gemini CLI and others — [agentskills.io](https://agentskills.io/); [spec repo](https://github.com/agentskills/agentskills); [Simon Willison, 2025-12-19](https://simonwillison.net/2025/dec/19/agent-skills) (adoption counts are third-party)
- Microsoft Agent Framework 1.0 lists "Skills (reusable instruction, script, and resource packages)" as a preview feature — [Agent Framework 1.0 announcement](https://devblogs.microsoft.com/agent-framework/microsoft-agent-framework-version-1-0/)

### Inferences
- Do not make MCP the internal backbone of the in-app assistant. The in-process registry → IPageAction path keeps the user's session, company context and authorization without an OAuth hop. Add an MCP server later as a thin adapter over the same registry, for external clients such as the client portal's agent, partners, or desktop agents. With the C# SDK each registered act becomes an MCP tool, and the per-request user identity (JWT) is passed into the same authorizer.
- The stateless 2026-07-28 design matches an MVC app behind a load balancer. Plan → confirm can use Multi Round-Trip `input_required`, or return a "plan handle" that the client sends back on confirm. The SDK v1.0 targets 2025-11-25, so check SDK support for 2026-07-28 before building on stateless features.
- MCP Apps (server-declared HTML UI) is the protocol-level version of the "confirmation card" (see §6).
- Skills complement acts: SKILL.md gives how-to knowledge and points to acts, while acts are the only executable path. The existing loader already matches the standard. Progressive disclosure is essential for a 4B model's context, so load only the matched skill's body.

### Gaps
- I did not confirm whether the C# SDK has released 2026-07-28 (stateless) support as of December 2026.
- I did not fetch the normative agentskills.io/specification field list. Token figures are secondary.

---

## 4. Plan → confirm → execute, ReAct, plan-and-execute, workflow agents versus free agents, deterministic macros over existing services

### Takeaway
For business writes with a small model, the industry-recommended shape is a workflow (predefined code paths) with an LLM at the routing and slot-filling points, not an autonomous agent. Keep plan → confirm → run. Express multi-step jobs as deterministic macros (composite acts) or as a whole plan the model emits once and code validates. Frameworks now ship this as approval-required tools and checkpointed workflows.

### Cited Findings
- Workflows are "LLMs and tools orchestrated through predefined code paths". Agents "dynamically direct their own processes". Patterns: prompt chaining, routing, parallelization, orchestrator-workers, evaluator-optimizer. "Start with the simplest solution". Be wary of frameworks that hide prompts — [Anthropic, Building effective agents](https://www.anthropic.com/engineering/building-effective-agents)
- Small-model multi-turn function calling is weak (Qwen3-4B multi-turn about 22%; "miss parameter" about 15.5%) — [benchmarklist.com](https://benchmarklist.com/models/qwen3-4b-instruct-2507/)
- Programmatic Tool Calling (the model writes code that calls tools; only the final result returns) cut tokens by 37% on complex tasks for frontier models. Recommended for 3+ dependent calls — [Anthropic, Advanced tool use](https://anthropic.com/engineering/advanced-tool-use). Agent Framework announced "CodeAct" at BUILD 2026 — [Agent Framework at BUILD 2026](https://devblogs.microsoft.com/agent-framework/microsoft-agent-framework-at-build-2026-announce)
- Agent Framework 1.0 workflows: a graph engine with branching, fan-out and convergence, checkpointing and hydration for long-running work, and human-in-the-loop approvals with pause/resume — [Agent Framework 1.0](https://devblogs.microsoft.com/agent-framework/microsoft-agent-framework-version-1-0/)
- Tool approval in .NET: wrap a function in `ApprovalRequiredAIFunction` (Microsoft.Extensions.AI). The run returns `FunctionApprovalRequestContent`, and the caller approves or rejects before execution — [Learn: tool approval](https://learn.microsoft.com/en-us/agent-framework/agents/tools/tool-approval); [Learn: AG-UI human-in-the-loop](https://learn.microsoft.com/en-us/agent-framework/integrations/ag-ui/human-in-the-loop)

### Inferences
- Keep IPageAction's plan → confirm → run, with authorization re-derived in both phases. It is the same contract as `ApprovalRequiredAIFunction`, with a stronger guarantee. The plan should be a server-held, signed, short-lived object (plan id plus a hash of the resolved slots). Confirm runs exactly that plan, so the model cannot change the arguments between the two phases.
- Classify each act by risk: read (run without confirm), draft (fills a form, nothing saved), write (confirm card), irreversible or financial (confirm plus maybe step-up re-authentication). This lines up with the existing owner rule that every save asks first.
- Multi-step tasks ("create a customer, then an invoice for 3 items, then email it"): either (a) a hand-written composite act (macro) running in one transaction through existing services, or (b) the model emits a whole `plan: [ {act, slots}, ... ]` in one structured output. Code resolves references between steps ("$step1.customerId"), validates all steps, shows one confirm card listing every step, and runs them in order with rollback. Option (b) avoids the 4B multi-turn weakness, because the model makes one decision and code does the sequencing.
- Do not let the model call raw HTTP endpoints or generate SQL. Every act calls the same BL service the screen's controller calls (no second write path), so validation, events, audit and company scoping are reused.

### Gaps
- I found no rigorous public comparison of whole-plan versus ReAct for 3–8B models on business CRUD tasks. Evaluate internally.

---

## 5. Generating tool schemas from existing controllers, services or OpenAPI; reusing validation and the service layer

### Takeaway
.NET can generate function schemas from method signatures (`AIFunctionFactory` in Microsoft.Extensions.AI). MCP's C# SDK produces tools from attributed methods, and MCP now accepts full JSON Schema 2020-12. Auto-generation should produce a draft catalog. Exposure should be curated: wrap service methods (not controllers or raw OpenAPI), add hand-written bilingual descriptions and examples, and run the existing validators in the plan phase.

### Cited Findings
- Microsoft.Extensions.AI supplies `IChatClient` and middleware (automatic function invocation, OpenTelemetry, caching) through DI. Most apps reference `Microsoft.Extensions.AI` plus a provider library. The page was updated 2026-09-15 — [Learn: Microsoft.Extensions.AI](https://learn.microsoft.com/en-us/dotnet/ai/microsoft-extensions-ai)
- MCP tool `inputSchema`/`outputSchema` is now full JSON Schema 2020-12 (`oneOf`, `$ref`, `$defs`). Servers must not dereference external `$ref` and should cap schema depth — [MCP 2026-07-28 RC](https://blog.modelcontextprotocol.io/posts/2026-07-28-release-candidate/)
- Constrained decoding guarantees a valid structure, not a correct one, so server-side validation still matters — [vLLM docs](https://docs.vllm.ai/features/tool_calling.html)
- Poka-yoke argument design and clear boundaries between similar tools — [Anthropic, Building effective agents](https://www.anthropic.com/engineering/building-effective-agents)

### Inferences
- Build pipeline: a Roslyn or reflection scanner over BL service methods and their request DTOs produces candidate acts (DTO → JSON schema, DataAnnotations → constraints, enums → enum lists). A developer then curates: names, AR/EN descriptions, examples, risk level, permission key. A CI test then checks that every act has a description, examples, a permission, a RuleKey length under the limit, and so on.
- Prefer service-level DTOs over OpenAPI from MVC controllers. MVC actions return views, take form-bound models, and include anti-forgery and UI concerns. OpenAPI is only useful for the existing API controllers (portal, mobile).
- Slot schemas for a small model should be flat and simple: entity references as text names that a resolver turns into ids (§7), dates as ISO strings, money as decimal strings. Avoid deep nesting. Lines belong in a separate "add lines" step or a simple array.
- In the plan phase, run the same FluentValidation/DataAnnotations and the same domain guards the save button runs. Surface errors as "missing or invalid slot" questions, not failures.

### Gaps
- I did not fetch the AIFunctionFactory API reference or the MCP C# SDK attribute docs this session. Confirm exact API names (for example `[McpServerTool]`, `AIFunctionFactory.Create`) in the docs before coding.

---

## 6. .NET frameworks: Microsoft.Extensions.AI, Semantic Kernel, Microsoft Agent Framework, MCP C# SDK in 2026

### Takeaway
The stack is settled. Microsoft.Extensions.AI is the base abstraction (IChatClient, AIFunction, approvals, middleware). Microsoft Agent Framework 1.0 (GA April 2026) replaces Semantic Kernel and AutoGen for agents and workflows. The MCP C# SDK 1.0 covers protocol exposure. All three work with local models through Ollama or OpenAI-compatible endpoints (vLLM, llama.cpp server).

### Cited Findings
- Agent Framework 1.0 for .NET and Python, announced 2026-04-03 (one Microsoft post says 2026-04-02). It "unifies Semantic Kernel's foundations with AutoGen's orchestrations", ships migration guides for both, and promises stable APIs and long-term support. RC came 2026-02-19 — [Agent Framework 1.0](https://devblogs.microsoft.com/agent-framework/microsoft-agent-framework-version-1-0/); [RC announcement](https://devblogs.microsoft.com/foundry/microsoft-agent-framework-reaches-release-candidate/)
- 1.0 stable features: connectors including Ollama (the only local provider named), middleware, memory and context providers, a graph workflow engine with checkpointing, orchestrations (sequential, concurrent, handoff, group chat, Magentic-One), declarative YAML agents, MCP client, A2A ("1.0 support coming soon") — [Agent Framework 1.0](https://devblogs.microsoft.com/agent-framework/microsoft-agent-framework-version-1-0/)
- Preview in 1.0: DevUI, AG-UI (CopilotKit/ChatKit adapters), Skills, Agent Harness, Foundry hosted items — [Agent Framework 1.0](https://devblogs.microsoft.com/agent-framework/microsoft-agent-framework-version-1-0/). BUILD 2026 (June) announced the harness, hosted agents and CodeAct, with a sandboxed ShellExecutor that is .NET-only — [Agent Framework at BUILD 2026](https://devblogs.microsoft.com/agent-framework/microsoft-agent-framework-at-build-2026-announce)
- The Agent Framework 1.0 post does not declare Semantic Kernel end-of-life. It urges migration — [Agent Framework 1.0](https://devblogs.microsoft.com/agent-framework/microsoft-agent-framework-version-1-0/)
- MCP C# SDK v1.0, 2026-03-05 — [.NET Blog](https://devblogs.microsoft.com/dotnet/release-v10-of-the-official-mcp-csharp-sdk/)

### Inferences
- Lowest-risk adoption for this codebase: use Microsoft.Extensions.AI `IChatClient` pointed at the local model server. It gives telemetry and middleware without taking over control flow, and keeps the proven IPageAction registry and confirm UX. Adopt Agent Framework workflows only for long-running, checkpointed multi-step jobs (for example month-end close assistants), and AG-UI only after it leaves preview. This follows Anthropic's caution that frameworks hide prompts, which matters a lot when tuning prompts for a 4B model.
- Semantic Kernel should not be adopted new in late 2026. Its successor is Agent Framework.

### Gaps
- I could not confirm whether an InfoQ report of "Agent Framework harness GA" (August 2026) is accurate. I could not open the article.
- I did not confirm Microsoft.Extensions.AI's package version or GA date in December 2026. The Learn page exists and is current (2026-09-15) but does not state a version.

---

## 7. UI patterns (copilot fills the form, human presses save; generative UI; confirmation cards; undo) and memory/context (conversation state, entity resolution, disambiguation)

### Takeaway
The safest high-coverage pattern for a small model is "copilot fills, human saves": the act's output is a populated form or draft on the real screen, so the screen's validation and Save stay the only write path. For direct writes, use a server-rendered confirmation card listing resolved entities. Protocols now exist for this (AG-UI client tool calls; MCP Apps). Entity resolution should be deterministic code (search plus ranking plus a clarifying question), not the model guessing ids.

### Cited Findings
- AG-UI in Agent Framework (.NET): approval requests travel to the client as "client tool calls", and the client sends approve or reject back. It is mapped with `MapAGUIServer`. Status: preview — [Learn: AG-UI human-in-the-loop](https://learn.microsoft.com/en-us/agent-framework/integrations/ag-ui/human-in-the-loop); [Agent Framework 1.0 preview list](https://devblogs.microsoft.com/agent-framework/microsoft-agent-framework-version-1-0/)
- MCP Apps: servers ship interactive HTML that hosts render in a sandboxed iframe. Tools declare UI templates in advance so hosts can prefetch and review them — [MCP 2026-07-28 RC](https://blog.modelcontextprotocol.io/posts/2026-07-28-release-candidate/)
- MCP elicitation and Multi Round-Trip `input_required`: the server asks the user for missing input in the middle of a call. URL-mode elicitation handles sensitive steps — [MCP 2026-07-28 RC](https://blog.modelcontextprotocol.io/posts/2026-07-28-release-candidate/); [.NET Blog MCP SDK](https://devblogs.microsoft.com/dotnet/release-v10-of-the-official-mcp-csharp-sdk/)
- Agent Framework memory and context providers: conversation history, persistent key-value state, vector retrieval — [Agent Framework 1.0](https://devblogs.microsoft.com/agent-framework/microsoft-agent-framework-version-1-0/)
- Small-model memory and long-context weakness: Qwen3-4B BFCL Memory 17.6%, Long Context (multi-turn) 25.5% — [benchmarklist.com](https://benchmarklist.com/models/qwen3-4b-instruct-2507/)
- MCP stateless guidance: applications needing state should return an explicit handle that the model passes back as an argument — [MCP 2026-07-28 RC](https://blog.modelcontextprotocol.io/posts/2026-07-28-release-candidate/)

### Inferences
- Three UI modes per act, by risk: (1) Navigate and prefill: open the real screen with fields filled (query-string or posted draft) and the user presses Save. This reuses the existing confirm-before-save and validation-under-field rules for free, and suits the 80% of create/edit acts. (2) Confirmation card: a server-rendered theme card showing the human-readable plan with resolved names and photos, amounts and affected records, plus Confirm/Cancel (themed, never `confirm()`). (3) Read answers: render data with the existing list and report components, where the model only phrases the result.
- Undo: prefer business-level compensation (reverse posting, cancel document) over technical rollback. Offer "undo" only for acts whose service has a defined reversal, and record every agent-run act in the BusinessEvents audit with "via assistant" and the plan id.
- Conversation state should live server-side as a small structured "slot frame" (current act, filled slots, resolved entity ids, last referenced entities for "him/it"). Do not send long chat history to a 4B model. Each turn sends the frame plus the new utterance. This works around the weak memory and long-context scores.
- Entity resolution ("which Ahmed"): the model extracts a mention ("Ahmed", maybe with a role or type). Code searches the permitted entity set with Arabic normalization (alef and ya variants, «ال» stripping, Latin and Arabic transliteration), ranks by screen context, recency and the user's own records. One hit means auto-resolve and show it on the card. Several hits means a disambiguation chip list (photo, name, code, phone, last activity). No hit means offer to create. The model never invents ids. Ids exist only in the slot frame.
- Disambiguation for the act itself: if the top-2 retrieval scores are close or the model says "ask", show 2–3 act choices as buttons rather than guessing.

### Gaps
- I found no authoritative 2026 source specifically on "copilot fills the form" UX metrics, and none on generative UI beyond AG-UI and MCP Apps (CopilotKit docs not fetched). Entity-resolution guidance above is engineering inference, not cited research.
- I found no source quantifying Arabic entity-matching accuracy for local embedding models.
