# Vendor approaches: how ERP/CRM vendors turned products into "AI agent executes tasks on request" (state as of 2026-12-11)

Scope note: about 20 search and fetch calls. Primary vendor docs were preferred. Vendor-published metrics are marked as such. Older items (pre-2025) are flagged.

## Q1. SAP Joule / Joule agents & skills / Joule Studio / BTP

### Takeaway
SAP separates **skills** (deterministic, rule-based actions) from **agents** (planning-heavy, multi-step). Both are built in Joule Studio (SAP Build) and grounded in the SAP Knowledge Graph and Business Data Cloud. Authorization relies on SAP's central identity and authorization services. In 2026 the focus moved to gateways (an agent gateway, a planned Enterprise AI Gateway), MCP/A2A support and governance tooling. No local or on-prem model option was found.

### Cited Findings
- Joule Studio is a SAP Build capability for creating Joule agents and skills across SAP and non-SAP systems. Skills suit rule-based tasks; agents handle planning-heavy work. — [SAP Joule Studio](https://www.sap.com/mena/products/artificial-intelligence/joule-studio.html); [Joule Studio agent builder](https://www.sap.com/netherlands/products/financial-management/joule-studio-agent-builder.html)
- TechEd 2026 (article dated 29 Oct 2026):
  - Choice of "more than 70 AI models".
  - New controls show agent behaviour, the models used and spend.
  - Third-party agents can call Joule Agents through an **agent gateway that enforces access controls**.
  - A planned **SAP Enterprise AI Gateway** (on Integration Suite) would centralise authentication, policy enforcement, rate limits, monitoring, usage tracking and auditing of AI traffic.
  - SAP names **A2A and MCP** as its interop protocols.
  - The AI Governance Assistant (EU AI Act risk classification) goes to early adopters in November.
  - Joule Studio runtime is free for select customers through December 2026.
  - Grounding: the SAP Knowledge Graph gains customer-specific data, and the Business Data Cloud **Ontology Manager** (beta) lets customers add ontologies.
  — [SAPinsider, TechEd 2026](https://sapinsider.org/blogs/sap-teched-2026-new-tools-to-build-and-govern-ai-agents/)
- SAP says agents rely on SAP's central identity and authorization services (2025 announcement). — [SAP News](https://news.sap.com/?p=237196)
- Q1 2026 release highlights cover new Joule agents. — [SAP Business AI release highlights Q1 2026](https://news.sap.com/2026/04/sap-business-ai-release-highlights-q1-2026/)

### Inferences
- Two ideas transfer to a local-model build: (a) the skill/agent split, where a skill is a deterministic, parameterised business action and an agent is an LLM planner over skills; (b) a gateway that enforces access on every agent-to-system call. The 70-model catalogue shows SAP treats the model as replaceable.
- Grounding through a business ontology or knowledge graph (entity names, relations, synonyms) is a model-agnostic pattern. It is especially relevant for Arabic synonym matching.

### Gaps
- Exact per-skill authorization config (for example, whether a skill runs as the end user via principal propagation) was not confirmed from 2026 docs.
- No public SAP accuracy or resolution numbers were found.

## Q2. Microsoft: Business Central agents, D365 F&SCM MCP, Copilot Studio

### Takeaway
Microsoft offers the most concrete, transferable design:
- **The agent is its own user account.** It has its own permission sets and UI profile. Every record it touches carries the agent's user ID.
- **Every outbound message and key operation is reviewed by a human.** A per-task timeline is kept.
- **ERP approval workflows apply to the agent like any user.**
- **Hard scope limits.** For example, the Sales Order Agent never posts documents and never sets prices.

For F&SCM, Microsoft moved from 13 hand-written MCP tools to a **dynamic MCP server**: `api_find_actions` plus `api_invoke_action` over the app's business logic, with the agent authenticated as a real D365 user. Copilot Studio adds human-in-the-loop connector actions (approvals, request for information).

### Cited Findings
- **Business Central Sales Order Agent (doc updated 23 Oct 2026):** — [MS Learn FAQ](https://learn.microsoft.com/en-us/dynamics365/business-central/faqs-sales-order-taker-agent)
  - It handles email request → customer lookup → availability check → quote → follow-up → convert to order.
  - It is triggered by a scheduled email dispatcher.
  - **Runs as its own user.** It only gets its predefined permission sets plus a UI role (profile). It can only use the pages, fields and actions in that profile. It does not see the reviewer's personalisations.
  - **Human in the loop.** Notifications appear on the role center before any outbound email, when the agent is blocked, and when approval is needed. Review is required for all inbound and outbound messages.
  - **Timeline and audit.** Each task has a timeline of agent and human steps, with reasoning and citations for suggested values. All actions carry the agent's user ID. Standard **approval workflows** can gate agent changes, for example releasing a quote.
  - **Hard limits.**
    - Works only on sales quotes and orders.
    - Creates no items, customers or contacts.
    - **Does not post documents.**
    - Changes quotes but not orders.
    - Handles at most 15 lines per document.
    - Will not provide or change prices or discounts by email; those come from BC's own pricing logic.
  - **Customer matching.** Customers are matched only by sender email against the contact E-Mail field.
  - **Language.** Mixed-language input lowers quality because matching relies on string similarity. Validated only in specific languages.
  - **Evaluation.** A test suite of 70+ accuracy cases covering quotes, customers, items, units of measure, attachments, safety/guardrails ("prevention of unauthorized promises") and out-of-scope handling.
  - **Data retention.** Prompts and responses are kept for 20 days.
  - **Prompts are public.** The agent's prompt instructions are published on GitHub (microsoft/BCApps SalesOrderAgent/.resources/Prompts). Partners cannot extend the agent yet.
- **Configuration access.** Only users with "Can Configure" can configure the agent. It is labelled a production-ready preview. — [Sales order agent](https://learn.microsoft.com/en-gb/Dynamics365/business-central/sales-order-agent); [Supervise agent tasks](https://learn.microsoft.com/en-ie/dynamics365/business-central/supervise-agent-tasks)
- **D365 Finance & SCM MCP server:**
  - It is a **dynamic** framework for agents to perform data operations and call business logic. Core tools are `api_find_actions` and `api_invoke_action`.
  - The original static server (Build 2025, **13 tools**) is retired in 2026 because of scale and extensibility limits.
  - **Agents must authenticate as a valid D365 user** (Entra ID), with an allowed-clients list.
  - Supports **en-US only**.
  - Microsoft recommends Claude Sonnet 4.5 for agents on it.
  — [MS Learn copilot-mcp](https://learn.microsoft.com/en-us/dynamics365/fin-ops-core/dev-itpro/copilot/copilot-mcp); [Build agent with MCP](https://learn.microsoft.com/en-us/dynamics365/fin-ops-core/dev-itpro/copilot/build-agent-mcp); [MS D365 blog](https://www.microsoft.com/en-us/dynamics-365/blog/?p=196244)
- **Copilot Studio:**
  - Agent flows run on demand, on a schedule or on an event.
  - The "Human in the loop" connector provides approvals (including multi-stage "advanced approvals", in preview) and "Request for information" (preview), which pause a flow for human input.
  - Autonomous-agent guidance: require approval or confirmation before sensitive actions, and keep audit logs of triggers, decisions and actions.
  - Each flow action consumes capacity; runs are blocked when capacity runs out.
  — [Flows overview](https://learn.microsoft.com/microsoft-copilot-studio/flows-overview); [Advanced approvals](https://learn.microsoft.com/en-us/microsoft-copilot-studio/flows-advanced-approvals); [HITL connector](https://learn.microsoft.com/en-us/connectors/advancedapprovals/); [Autonomous agents guidance](https://learn.microsoft.com/en-us/microsoft-copilot-studio/guidance/autonomous-agents)

### Inferences
- Patterns that carry over regardless of model:
  - an agent principal with its own least-privilege role;
  - UI-profile scoping;
  - "draft, never post" (the agent prepares documents; humans post or release);
  - existing approval workflows reused as the gate;
  - a per-task timeline with citations;
  - an evaluation suite of about 70 scenario tests per agent.
- The dynamic find/invoke-action pattern shows that hand-written tool lists do not scale on a big ERP. A **searchable action catalogue** is the replacement, and it is well suited to small local models because only the relevant actions are loaded into context.
- Microsoft's own limitations (en-US only; mixed-language input degrades matching) show that Arabic support is not solved by vendors either. It needs dedicated work.

### Gaps
- No published production accuracy or adoption numbers for BC or F&SCM agents were found.
- The GA status of the dynamic MCP server is unclear; some pages still say Preview.

## Q3. Oracle Fusion AI Agent Studio; NetSuite

### Takeaway
Oracle builds agents inside Fusion (AI Agent Studio, since the 24B release). Agent **tools** are Fusion business objects and APIs. Agents **respect native Fusion security and role-based access**. Explicit **approval steps** and a **Human Approval node** (Chat or Email, with approve/reject branches) are available in workflow agents.

NetSuite exposes an **MCP server (AI Connector Service)** that **refuses Administrator or full-permission roles**. Users must connect with a reduced, dedicated role, and tools never exceed that role's permissions.

### Cited Findings
- **Fusion AI Agent Studio:**
  - Built inside Fusion Applications.
  - Tool types include Fusion business objects.
  - Agents respect Fusion security and role-based access controls.
  - An approval step can be added before certain agent actions.
  — [Oracle docs, Get started](https://docs.oracle.com/en/cloud/saas/fusion-ai/aiaas/get-started.html); [Key capabilities](https://docs.oracle.com/en/cloud/saas/fusion-ai/aiaas/key-capabilities.html); [Fusion COE blog](https://blogs.oracle.com/fusioncoe/understanding_ai_agent_studio)
- **Human Approval node:**
  - Halts a workflow agent and sends the request to a reviewer by Chat or Email (with timeouts).
  - Branches on approve or reject.
  - A variant lets the reviewer request changes and regenerate output.
  - An older learning page lists it as "coming soon"; availability should be checked per release.
  — [Oracle Fusion COE blog](https://blogs.oracle.com/fusioncoe/human-approval-node-in-workflow-agents)
- **Oracle Integration Cloud.** Integrations act as agent tools. — [OIC docs](https://docs.oracle.com/en/cloud/paas/application-integration/aiagents/how-integrations-and-ai-agents-fit-together.html)
- **NetSuite AI Connector Service (MCP):**
  - Cannot run under the Administrator role or full-permission roles. It needs the "MCP Server Connection" permission plus OAuth 2.0 token login.
  - Tools give no access beyond the connecting role.
  - Free service; MCP Standard Tools is a free SuiteApp.
  — [NetSuite FAQ](https://docs.oracle.com/en/cloud/saas/netsuite/ns-online-help/article_4160616848.html); [Required permissions](https://docs.oracle.com/en/cloud/saas/netsuite/ns-online-help/section_0714080625.html); [MCP Standard Tools SuiteApp](https://docs.oracle.com/en/cloud/saas/netsuite/ns-online-help/article_143403258.html)

### Inferences
- NetSuite's "no admin role for AI" rule is a cheap, strong guardrail: an AI session should never inherit superuser rights.
- Oracle's approval node with approve, reject and request-changes branches is a useful UX template for confirmation before writes.

### Gaps
- No Oracle or NetSuite accuracy or adoption numbers were found.
- "SuiteAgent" could not be verified as a real product name.

## Q4. Salesforce Agentforce (Atlas, topics/subagents, actions, Trust Layer, customer-facing results, failures)

### Takeaway
Agentforce moved from mostly LLM-driven reasoning (2024–25) to **hybrid reasoning with Agent Script** (GA February 2026):
- Agents compile to an **Agent Graph** that the **Atlas** engine executes as a state machine.
- Deterministic nodes run as code; the LLM is called only where there are prompt instructions.
- Actions are hidden from the LLM unless an `available when` gate is true.
- Business rules (limits, entitlement checks) are coded, not prompted.

The pivot followed public admissions that executive trust in LLMs had declined (The Information, December 2025).

On Salesforce's own help site, Agentforce reported about 85% resolution in 2025. In September 2026 Salesforce moved help.salesforce.com to **Intercom's Fin**, which reports **62% resolution** since launch. A critical prompt-injection flaw (**ForcedLeak**, CVSS 9.4) showed that customer-submitted data can hijack an internal agent.

### Cited Findings
- **Architecture (Agent Script / hybrid reasoning, Architect docs):** — [Salesforce Architect](https://architect.salesforce.com/docs/architect/fundamentals/guide/hybrid-reasoning-agentforce-builder-agent-script)
  - "Topics" are renamed "subagents". Each has `before_reasoning`, `reasoning` and `after_reasoning` blocks.
  - Actions that call Flow, Apex or REST run deterministically, with no model call.
  - Atlas is a state-machine executor. It enforces guard clauses and routing rather than inferring them.
  - `available when` conditions remove actions from the LLM's tool list.
  - Gate variables must be set by code, not by the LLM.
  - Business rules such as transfer limits are enforced in code.
  - There is a groundedness-validation LLM call.
  - Preview and Simulate mode simulates actions without executing them.
  - Results pass through the Trust Layer with audit logging.
  - The prior design needed at least 3 LLM cycles for simple interactions and 5+ for multi-step ones.
  - GA February 2026.
- **Salesforce's own framing.** LLMs "skip steps, ignore rules, and hallucinate". Phrases like "always", "before" and "never" are compiled into deterministic logic. — [Salesforce reliable agents guide](https://www.salesforce.com/uk/agentforce/resources/reliable-ai-agents-guide/)
- **Trust decline (The Information, December 2025).** Salesforce executives said trust in generative AI had declined over the year; one SVP said "All of us were more confident about large language models a year ago". Vivint was cited as a case where generative logic was replaced by deterministic triggers. Salesforce calls the "lost trust" framing an oversimplification. — [The Information](https://feature.theinformation.com/articles/salesforce-executives-say-trust-generative-ai-declined); [The Decoder](https://the-decoder.com/salesforce-executives-signal-declining-trust-in-large-language-models/); [SalesforceBen](https://www.salesforceben.com/is-salesforce-losing-confidence-in-llms/)
- **Customer-facing numbers (vendor-published):** — [Customer Zero](https://www.salesforce.com/agentforce/case-study/customer-zero); [Support metrics post](https://www.salesforce.com/blog/support-metrics-agentforce/); [Salesforce learnings](https://salesforce.com/news/stories/ai-agent-customer-service-salesforce-learnings)
  - Help.salesforce.com gets 60M+ visits a year.
  - Agentforce Help Agent (launched 2024): 6M+ conversations and more than $100M in annualised support savings.
  - **Help Agent powered by Fin:** launched September 2026 in 16 days, ramped from 1% to 100% of traffic over several weeks. It reports **62% resolution and a 75% CX score** since launch, in 14 languages. The stated reason is only "culture of experimentation".
  - Earlier, Salesforce reported about 85% resolution about ten months after launch, and only about 4% of conversations handed to humans.
  - Salesforce's "resolution" means the conversation ended without a human handoff. A separate "customer-confirmed resolution" metric exists, so the rates depend on the definition used.
- **Salesforce-sponsored survey.** 40% of AI-involved case resolutions are completed fully autonomously. — [State of Service: AI Agents Edition](https://www.salesforce.com/service/resources/state-of-service-ai-agents-edition/)
- **ForcedLeak (reported 28 Jul 2025, disclosed September 2025, CVSS 9.4):**
  - The attacker planted instructions in the Web-to-Lead Description field (42K characters).
  - When an employee later queried the lead, Agentforce executed them.
  - CRM data was exfiltrated through an image URL on an expired but allowlisted domain bought for $5.
  - Fix: trusted-URL allowlists enforced from 8 Sep 2025.
  — [The Register](https://www.theregister.com/2025/09/26/salesforce_agentforce_forceleak_attack/); [The Hacker News](https://thehackernews.com/2025/09/salesforce-patches-critical-forcedleak.html); [Simon Willison](https://www.simonwillison.net/2025/Sep/26/agentforce)

### Inferences
- The most important transferable lesson: **let the LLM classify intent and fill parameters, and run the action as code.** This hybrid pattern suits a small local model best, because the model only routes and extracts while code enforces the rules.
- Salesforce replaced its own support agent with a third-party one, and the reported resolution rate went from about 85% to 62%. Either the metric definitions differ or real-world resolution is below the vendor's early claims. Treat any resolution rate as definition-dependent.
- ForcedLeak shows that customer-supplied text (portal forms, emails, tickets) must be treated as untrusted data inside prompts. Outbound URLs and rendered markup must also be restricted. This is critical for a customer portal agent.

### Gaps
- No independent, third-party measured Agentforce accuracy was found.
- The exact running-user model for Agentforce service agents (the agent user versus the end user) was not confirmed in this pass.

## Q5. ServiceNow, Workday, Odoo, Zoho

### Takeaway
ServiceNow has the most explicit authorization model:
- ACLs decide who may **invoke** an agent.
- During execution the agent runs as a **dynamic user**, inheriting the invoker's roles (optionally narrowed by **role masking**), or as a dedicated **AI user**.
- **Supervised mode** requires per-tool human approval before sensitive actions.
- New instances are deny-by-default.

Workday's distinctive idea is a governance registry of agents: the **Agent System of Record**, linked to Entra Agent ID.

Odoo 19: an **AI server action** acts as "manager" and **tools** as "workers"; tools execute unconditionally once called. Topics grant permission for specific actions.

Zoho: agents use API tools defined from predefined APIs or uploaded **YAML (OpenAPI-like) specs with OAuth scopes**, and have role-based permissions like human users.

### Cited Findings
- **ServiceNow:** — [ServiceNow docs, ACLs and role masking](https://www.servicenow.com/docs/r/intelligent-experiences/enable-ai-experiences/acls-and-rolemasking.html); [Security implementation](https://www.servicenow.com/docs/r/intelligent-experiences/aia-security-implementation.html)
  - ACLs control invocation, not what the agent does while running.
  - The run-as identity is either a "Dynamic user" (inherits the invoker, the default) or an "AI user" (its own roles).
  - Role masking narrows a dynamic user's roles.
  - Supervised mode, set per tool, requires human approval before sensitive actions.
  - Deny-by-default ACL posture on new instances.
  - AI Control Tower provides central visibility and lifecycle governance.
- **Workday:**
  - The Agent System of Record (now GA) is a single place to register, manage and activate Workday, partner, customer-built and third-party agents.
  - 65+ partners connect.
  - Integrated with Microsoft Entra Agent ID for verified agent identities.
  - Flowise Agent Builder is a low-code builder inside Workday Build.
  — [Workday blog, ASOR GA](https://blog.workday.com/en-us/managing-ai-powered-future-of-work.html); [Workday newsroom, June 2025](https://newsroom.workday.com/2025-06-03-Workday-Announces-New-AI-Agent-Partner-Network-and-Agent-Gateway-to-Power-the-Next-Generation-of-Human-and-Digital-Workforces?asPDF=1); [CIO](https://www.cio.com/article/4057792/workday-unveils-new-agents-a-new-cloud-and-a-developer-platform.html)
- **Odoo 19:**
  - AI server actions extend the automation framework for decisions that fixed conditions cannot express.
  - The AI is the manager and tools are workers. A tool "will execute unconditionally, unless the code itself prevents it".
  - Where the behaviour already exists, the AI only selects parameters and Odoo executes it.
  — [Odoo 19 docs, AI server actions](https://www.odoo.com/documentation/19.0/applications/productivity/ai/server-actions.html)
  - In Helpdesk, topics grant the agent permission to perform specific actions. — [Odoo 19 docs, AI in support](https://www.odoo.com/documentation/19.0/applications/productivity/ai/support_operations.html)
  - Odoo Experience 2025 showed agents taking actions such as creating calendar events. — [Odoo Experience 2025 talk](https://www.odoo.com/event/odoo-experience-2025-6601/track/odoo-ai-build-custom-agents-to-streamline-your-operations-8764)
- **Zoho Zia Agents:**
  - Operate within granular permissions, curated knowledge and guardrails. — [Zia Agent Studio](https://www.zoho.com/zia/agents/agent-studio.html)
  - In Desk, the agent gets a role (Agent, Admin, Light Agent, Custom) plus departments. — [Zoho Desk help](https://help.zoho.com/portal/en/kb/desk/agentic-ai/articles/building-and-deploying-custom-ai-agents-in-zoho-desk)
  - Tools come from predefined APIs or uploaded YAML that must include OAuth scopes. Guidance advises backups if an agent can create, update or delete data. — [ManageEngine FAQ](https://pitstop.manageengine.com/portal/en/kb/articles/getting-started-with-zia-agents-servicedesk-plus-cloud-faqs)
  - Launched February 2025. — [YourStory](https://yourstory.com/2025/02/zoho-launches-zia-agents-fuel-autonomous-ai-across-its-product-suite)

### Inferences
- ServiceNow's split is the cleanest model to copy: invoke-permission, then execution identity (the user, narrowed), then per-tool supervision flag.
- Odoo's warning that tools run unconditionally once called means authorization must live in the tool code, not in the prompt.

### Gaps
- No published resolution or accuracy numbers for ServiceNow, Workday, Odoo or Zoho agents were found in this pass.

## Q6. Common patterns, published numbers and incidents

### Takeaway
Every vendor converges on the same architecture:
1. A **registry or catalogue of typed actions** that wrap existing business logic. Names vary: skills, actions, tools, server actions, topics or subagents.
2. An LLM that selects and fills an action, increasingly **gated by deterministic code**.
3. **Identity.** Either the agent is its own least-privilege user (BC, ServiceNow AI user, NetSuite non-admin role) or it inherits the invoking user's permissions (ServiceNow dynamic user, D365 MCP, Fusion RBAC).
4. **A human checkpoint** before external communications and before high-impact writes, using existing approval workflows.
5. **A timeline or audit trail** under the agent's ID.
6. **Simulation and test suites.**
7. **Central governance** (Control Tower, ASOR, AI Gateway).
8. **Restricted writes.** Agents draft; humans post or release (BC never posts and never sets prices).

Published success numbers are almost all vendor-reported and defined differently. Failure evidence comes from incidents and analyst forecasts.

### Cited Findings
- **Gartner (June 2025).** Over 40% of agentic AI projects will be cancelled by end-2027 because of cost, unclear value or inadequate risk controls. "Agent washing" is widespread: only about 130 of thousands of vendors offer genuine agentic features. At least 15% of day-to-day work decisions will be autonomous by 2028. — [Gartner press release](https://www.gartner.com/en/newsroom/press-releases/2025-06-25-gartner-predicts-over-40-percent-of-agentic-ai-projects-will-be-canceled-by-end-of-2027)
- **Cursor "Sam" support bot (April 2025).** The bot invented a "one device per subscription" policy to explain a logout bug. Users cancelled subscriptions; the company apologised and refunded. — [Fortune](https://fortune.com/article/customer-support-ai-cursor-went-rogue/); [eWeek](https://www.eweek.com/news/cursor-ai-chatbot-hallucination-fake-policy); [AI Incident Database](https://incidentdatabase.ai/entities/anysphere/)
- **ForcedLeak (Agentforce, 2025).** Indirect prompt injection through a public web form led to CRM data exfiltration; see Q4. — [The Register](https://www.theregister.com/2025/09/26/salesforce_agentforce_forceleak_attack/)
- **Salesforce support metrics.** About 85% (2025, Agentforce), then 62% (Fin, since September 2026), with resolution defined as no handoff. — see Q4 sources.
- **Microsoft BC guardrails.** Explicit "prevention of unauthorized promises (discounts, services)" test category, and no pricing by email. — [MS Learn FAQ](https://learn.microsoft.com/en-us/dynamics365/business-central/faqs-sales-order-taker-agent)

### Inferences
- **Patterns that do not depend on the model:**
  - the action catalogue over existing service-layer methods;
  - permission checks inside each action;
  - an agent principal with least privilege, or the user's identity narrowed;
  - plan, confirm, execute for writes;
  - "draft, never post" for financial documents;
  - a per-task timeline;
  - deterministic gates;
  - an evaluation suite per agent;
  - untrusted-input handling for portal and email text;
  - URL and markup allowlists on agent output.
- **Patterns tied to the vendor's cloud:** model catalogues, Trust Layer zero-retention with cloud LLM providers, and consumption billing. They do not transfer, but they are not needed locally.
- **For customer-facing (portal) agents**, the evidence (Cursor, Salesforce, BC's no-pricing rule) points to:
  - answer only from grounded records and policies;
  - never invent policy;
  - never commit prices, discounts or refunds without code or a human;
  - easy human handoff;
  - treat all customer text as untrusted (ForcedLeak).

### Gaps
- **Air Canada chatbot ruling (Moffatt v. Air Canada, Feb 2024, pre-2025).** The searches returned nothing on it, so it is not verified here. It is commonly cited as a tribunal holding the airline liable for its chatbot's wrong bereavement-fare answer; confirm before citing.
- **No independent (non-vendor) benchmark** was found of ERP agent task-completion accuracy in production.
- **No vendor publishes Arabic-specific agent accuracy.** Microsoft explicitly limits the F&SCM MCP server to en-US and warns that mixed-language input degrades the BC agent.
- **Forrester 2026 reports** on agentic ERP were not retrieved.
