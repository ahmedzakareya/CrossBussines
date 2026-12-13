# Local (self-hosted, open-weight) LLMs for an Arabic/English tool-calling business agent: models, quantization, serving, hardware (as of 2026-12-11)

Scope note: notes are dense and sourced. Many 2026 figures come from aggregators or vendor blogs and are flagged that way. The official BFCL table fetched (data_overall.csv) is dated 2026-04-12 and has **no Qwen3.5/3.6/3.8, gpt-oss, or Gemma 4 rows**. Newer numbers for those come from model cards or third parties.

## 1. Function-calling benchmarks: which open models call tools reliably, and how accuracy degrades

### Takeaway
On the official BFCL v4 (snapshot 2026-04-12), the best open model is GLM-4.6 (72.4% overall, MIT license). Qwen3 dense models sit far lower (Qwen3-32B 48.7%, Qwen3-4B-2507 35.7%). The gap comes almost entirely from multi-turn, web-search and memory (agentic) categories. Single-call accuracy ("non-live") is 85-90% for almost every model of 4B and up. The newer Qwen3.5 generation (Feb 2026, Apache-2.0) reports BFCL-V4 of 67-72 and tau2 of 79-81 on its own model card at 27B / 35B-A3B / 122B-A10B. That is a large jump over the Qwen3-4B the platform runs today (BFCL-V4 ≈ 35.7 official; Qwen3.5-4B ≈ 50 per third party).

### Cited Findings
**Official BFCL V4 (gorilla.cs.berkeley.edu, last updated 2026-04-12), columns: Overall / Multi-turn / Web-search / Memory / Non-live / Live / license** — [BFCL data_overall.csv](https://gorilla.cs.berkeley.edu/data_overall.csv); [BFCL leaderboard page](https://gorilla.cs.berkeley.edu/leaderboard.html)
- Reference proprietary: Claude-Opus-4.5 (FC) 77.47 / 68.38 / 84.50 / 73.76 / 88.58 / 79.79 (rank 1).
- GLM-4.6 (FC thinking): 72.38 / 68.00 / 77.50 / 55.70 / 87.56 / 80.90, MIT (rank 4, best open).
- Kimi-K2-Instruct (FC): 59.06 / 50.63 / 66.50 / 29.03 / 81.60 / 78.68, modified-MIT.
- Command A Reasoning: 57.06, **CC-BY-NC 4.0 (no commercial use)**.
- DeepSeek-V3.2-Exp (Prompt+Thinking): 56.73 / 44.88 / 58.00 / 44.09 / 85.52 / 76.02, MIT.
- xLAM-2-32b-fc-r: 54.66, multi-turn 69.50 but web search 25.50. xLAM-2-70b: 53.07, multi-turn 77.38 (best multi-turn of all models). xLAM-2-8b: 46.68, multi-turn 70.00. xLAM-2-3b: 41.22, multi-turn 58.38. **All xLAM are cc-by-nc-4.0 (non-commercial).**
- Qwen3-235B-A22B-Instruct-2507 (Prompt) 52.15. Qwen3-32B (FC) 48.71 (MT 47.87). Qwen3-8B (FC) 42.57 (MT 41.75). Qwen3-30B-A3B-Instruct-2507 (FC) 41.39 (MT 30.00). Qwen3-14B (FC) 41.03. **Qwen3-4B-Instruct-2507 (FC) 35.68 (MT 22.12, web 3.00, non-live 87.88, live 76.39)**. Qwen3-1.7B 28.41. Qwen3-0.6B 23.93. All Apache-2.0.
- Nanbeige4-3B-Thinking-2511: 51.40 (MT 51.12), Apache-2.0. A notable 3B model.
- ToolACE-2-8B: 42.44 (Apache-2.0). Hammer2.1-7b: 31.67 (cc-by-nc-4.0).
- Llama-4-Maverick: 37.29. Llama-4-Scout: 28.13. Llama-3.3-70B: 31.90 (MT 21.50). Llama-3.1-8B: 25.83 (Llama community licenses).
- Gemma-3-27b-it: 29.47 (MT 10.75). Gemma-3-12b: 30.43. Gemma-3-4b: 19.62. Phi-4: 28.79 (MT 3.88). Granite-3.2-8B: 26.87. Ministral-8B: 11.10.
- gpt-oss-20b/120b and MiniMax: **not present** in the official snapshot.

**Newer model-card / third-party figures (not on the official table)**
- Qwen3.5 model card (Apache-2.0, Feb 2026, 201 languages and dialects, 262K native context): BFCL-V4 = 68.5 (27B), 72.2 (122B-A10B), 67.3 (35B-A3B). TAU2-Bench = 79.0 / 79.5 / 81.2. Multilingual MMMLU 85.9 (27B). — [HF Qwen/Qwen3.5-27B](https://huggingface.co/Qwen/Qwen3.5-27B)
- Third-party BFCL-v4 for Qwen3.5 sizes (reviewed 2026-07-18): 397B-A17B 0.729, 27B 0.685, 9B 0.661, **4B 0.503**, 2B 0.436. Page calls 27B "single-GPU sweet spot", 9B usable, 4B marginal. — [d-central.tech](https://d-central.tech/local-llm-agent-capability/) (unverified against the official board)
- Same page: Qwen3 dense on tau2-Telecom: 14B 32%, 4B-2507 27% (citing arXiv 2511.15718). GLM-4.5: tau-bench 70.1%, BFCL-v3 ~76.7% (MIT, 106B-A12B "Air" variant). IBM Granite 4.1 BFCL-v3: 8B 68.27%, 30B 73.68%. DeepSeek-V3.2 tau2: airline 63.8, retail 81.1, telecom 96.2. Gemma 4 (released 2026-03-31) and Phi-4-mini figures on that page are third-party/unverified. Command R7B is non-commercial. — [d-central.tech](https://d-central.tech/local-llm-agent-capability/)
- Qwen3.6 (27B dense, 35B-A3B MoE): Apache-2.0 per SGLang docs, native tool calling with the `qwen3_coder` parser. — [SGLang Qwen3.6 cookbook](https://lmsysorg.mintlify.app/cookbook/autoregressive/Qwen/Qwen3.6). One review claims the larger MoE variants carry the Tongyi Qianwen license, which conflicts with the docs. — [Towards AI](https://pub.towardsai.net/qwen-3-6-reviewed-the-open-weight-coder-that-just-crashed-the-frontier-party-3b2e3e37ba34?gi=af3d258d79d8)
- Qwen3.8-27B (Aug 2026, Apache-2.0, dense vision-language, 262K → 1M context): versus Qwen3.6-27B, CoWorkBench 70.7 vs 61.0, OSWorld-Verified 84.3 vs 63.9, WebArena-Verified 64.8 vs 48.8, Terminal Bench 2.1 73.0 vs 63.4. **No BFCL/tau2 rows on the card.** — [HF Qwen/Qwen3.8-27B](https://huggingface.co/Qwen/Qwen3.8-27B). Pydantic's tool-calling leaderboard: Qwen3.8-27B combined tool-calling avg 56.9%, rank 34/44. — [pydantic.dev](https://pydantic.dev/models/list/qwen3.8-27b/customer_support/)
- tau2 aggregator (2026-08-16): GLM-5.2 99.1, GLM-4.7-Flash 98.8, Qwen3.6-27B 94.2, gpt-oss-120b 65.8, gpt-oss-20b 60.2. — [pricepertoken tau2](https://pricepertoken.com/leaderboards/benchmark/tau2) (aggregator; scores near 99 suggest a single domain such as telecom. Treat with caution.) gpt-oss-120b(low) on tau2-telecom: 45%. — [benchmarklist](https://benchmarklist.com/benchmarks/tau2_bench_telecom/)

**Degradation with multi-turn, multi-step and context**
- Across BFCL, single-call non-live accuracy is ~85-90% for most models of 4B and up. Multi-turn drops to 22% (Qwen3-4B), 42% (Qwen3-8B), 48% (Qwen3-32B) and 68% (GLM-4.6). Web-search and memory agentic subsets drop to near zero for most models under 10B (e.g., Qwen3-4B web 3.0%). — [BFCL csv](https://gorilla.cs.berkeley.edu/data_overall.csv)
- A field study (arXiv 2610.09021) tested 9 models from 0.8B to frontier on 5 call sites of a home-automation agent (2,520 scored calls). The best local model was statistically indistinguishable from hosted models at 4 of 5 sites (intent routing, action classification, registry grounding, planning). Code generation was the exception. Routing each site to its best local model scored 91.8% vs 95.4% for the best overall setup. Gemma4-E2B actuated on 87.2% of requests for devices the site does not own (a hallucinated-action risk). A 4B model was worse than its 2B sibling at grounded actuation. — [arXiv 2610.09021](https://arxiv.org/abs/2610.09021)

### Inferences
- For a business agent that must do multi-step, multi-turn work, the relevant number is BFCL multi-turn/agentic, not "non-live". The current Qwen3-4B (MT 22%) is the weak point. Moving to the Qwen3.5/3.6/3.8 27B dense or 35B-A3B MoE class (BFCL-V4 ~67-69, tau2 ~79-94) is the main accuracy lever. All of these are Apache-2.0.
- Avoid xLAM, Hammer (mostly), Command R/A, and ToolACE derivatives of non-commercial bases for a commercial product. Their licenses are non-commercial even though xLAM's multi-turn scores are excellent.
- GLM-4.5-Air / GLM-4.6 / GLM-4.7-Flash (MIT) are the strongest permissive alternatives if a larger server is available.

### Gaps
- There is no official BFCL row for Qwen3.5/3.6/3.8, gpt-oss, or Gemma 4. Their scores come only from the model card or third parties.
- The tau2 aggregator does not say which domain; values near 99 are suspicious.
- I found no published study of BFCL accuracy versus number of tools offered (e.g., 10 vs 100 tools) for these specific models. Treat tool-count degradation as something to measure in-house.

## 2. Arabic capability (MSA and dialects) and Arabic tool calling

### Takeaway
Arabic prompts measurably reduce tool-calling accuracy. Arabic tool descriptions reduce it further, so tool names and descriptions should stay in English. Arabic-specialised models (Falcon-H1 Arabic, ALLaM, Fanar, Jais 3) lead Arabic knowledge leaderboards, but none has a published, verified tool-calling score that beats Qwen-class models. The new Jais 3 family (Nov 2026, 0.9B-375B, claims agentic/MCP training) is the one to watch.

### Cited Findings
- "Arabic Prompts with English Tools" (arXiv 2601.05101, Jan 2026; BFCL adapted to Arabic) tested qwen3-4b-thinking, qwen3-30b, llama-3.3-70b, qwen3-4b and gpt-oss-20b. Arabic prompts drop accuracy by 5-10% on average, and tasks at 80-90% in English often fall to 40-60% in Arabic. English queries beat Arabic queries in 350 comparisons vs 10 (32 ties). English tool descriptions beat Arabic ones 322 vs 37, a "compounding language penalty". Multi-turn: English often <40%, Arabic often <20%. Parallel/multiple: EN 70-95% vs AR 50-75%. gpt-oss-20b scored 0 on parallel calls. Native function calling vs prompt-based invocation made no significant difference (117 vs 90, p≈0.118). qwen3-4b-thinking ranked best overall (avg rank 1.46). Caveat: the Arabic data was machine-translated. — [arXiv 2601.05101](https://arxiv.org/html/2601.05101)
- arabic-agent-eval: a small community benchmark with dialect splits (51 items covering MSA, Gulf, Levantine, Egyptian and Maghrebi; 22 Arabic-context functions; 7 OpenRouter models tested 2026-04-20). — [GitHub Moshe-ship/arabic-agent-eval](https://github.com/Moshe-ship/arabic-agent-eval)
- A paper on tool calling for Arabic LLMs (arXiv 2509.20957) converted two open tool-calling datasets to Arabic. It studies whether Arabic-specific tool data is needed versus cross-lingual transfer, and whether tool-specific fine-tuning helps. Numbers were not on the abstract page. — [arXiv 2509.20957](https://arxiv.org/abs/2509.20957)
- AISA-ArabicFC shared task (2026): one submission LoRA-fine-tuned ALLaM-7B for schema-constrained function calling. — [ArXivSignals 2610.37995](https://arxivsignals.io/papers/2610.37995)
- An MSA-Saudi paired tool-use test set (75 pairs, 5 mock tools, CC BY 4.0, July 2026) is reported by a vendor and was not verified directly. — [Bayanat Labs](https://www.bayanatlabs.com/insights/evaluating-arabic-ai-agents)
- Open Arabic LLM Leaderboard (OALL v2, which uses native benchmarks including ArabicMMLU, MadinahQA, AraTrust and ALRAGE): Falcon-H1 Arabic 34B 75.36%, 7B 71.47%, 3B 61.87%, reported to lead and ahead of Fanar-1-9B and ALLaM-7B. Falcon-H1 Arabic 34B is reported above Qwen2.5-72B and Llama-3.3-70B on Arabic (no numbers). The snapshot is "early 2026". — [annota8 (2026-07-19)](https://annota8.ai/blog/arabic-llm-benchmark-landscape-2026.html); [itbrief](https://itbrief.com.au/story/uae-s-falcon-h1-arabic-tops-open-arabic-llm-rankings)
- Model families: ALLaM (SDAIA/HUMAIN; 7B/13B/34B/70B; weights "partial"), Fanar (QCRI; 7B/~9B/27B; Fanar 2.0 is 27B multimodal), Jais (13B/30B). — [annota8](https://annota8.ai/blog/arabic-llm-benchmark-landscape-2026.html)
- Jais 3 (arXiv 2611.10224, submitted 2026-11-06): six open models from 0.9B to 375B, 512K context (except 0.9B), MSA plus major dialects. Trained for multi-step planning, tool/MCP calls, terminal and web search. It claims to match or beat comparable open models, but the abstract gives **no benchmark numbers**. — [arXiv 2611.10224](https://arxiv.org/abs/2611.10224). One secondary source says Jais 3 is Apache-2.0 in sizes 0.9B-32B (unverified). — [promptquorum](https://www.promptquorum.com/local-llms/best-arabic-local-llms-2026)
- Qwen3.5 is trained on 201 languages and dialects (Arabic not itemised on the page fetched). — [HF Qwen3.5-27B](https://huggingface.co/Qwen/Qwen3.5-27B)

### Inferences
- Recommended pattern: an English system prompt, English tool names and descriptions, and Arabic user text passed through. Optionally, the model can normalise or paraphrase a colloquial request into a short English or MSA intent before planning. This directly follows from the 322-vs-37 result.
- Use a strong general model (Qwen3.5/3.6/3.8 27B class) as the tool-calling brain. Consider an Arabic-specialised model only for Arabic-heavy generation (replies and summaries), and only after an in-house dialect test, because no specialised model has published tool-calling scores.
- Build an in-house Egyptian/Gulf test set of 100-300 real requests mapped to expected tool calls. The public dialect tool-calling sets are tiny (51-75 items).

### Gaps
- No verified Arabic tool-calling numbers exist for Qwen3.5+, Jais 3, Falcon-H1 Arabic or ALLaM.
- Exact licenses were not verified for Falcon-H1 Arabic (TII Falcon license, believed Apache-derived) or ALLaM.
- BALSAM results were not found.

## 3. Small-model strategies: LoRA fine-tuning, constrained decoding, routing

### Takeaway
Three levers make small and medium models reliable: (a) grammar- or JSON-schema-constrained decoding, which removes malformed calls; (b) per-call-site routing, where a small model classifies the intent and a larger model plans; and (c) LoRA on the app's own tools. Evidence: per-site routing to local models reached 91.8% vs 95.4% best-overall, and an ALLaM-7B LoRA was used for schema-constrained Arabic function calling.

### Cited Findings
- Per-call-site routing to the best local model gave 91.8% vs 95.4% for the best overall setup, with no per-call cost. Hosting only the 2 generative sites matched all-hosted (39/43 each). — [arXiv 2610.09021](https://arxiv.org/abs/2610.09021)
- Grammar-constrain models below ~8B; xgrammar is described as the standard, alongside llama.cpp GBNF and Outlines. Qwen3-4B-2507 is called "the smallest reliable Qwen tool-caller". — [d-central.tech](https://d-central.tech/local-llm-agent-capability/)
- LoRA on ALLaM-7B with schema-constrained function calling (AISA-ArabicFC 2026). — [ArXivSignals 2610.37995](https://arxivsignals.io/papers/2610.37995)
- Native function calling vs prompt-based calling: not significantly different for Qwen (p≈0.118). — [arXiv 2601.05101](https://arxiv.org/html/2601.05101)
- xLAM-2-8b (a fine-tuned tool specialist) reaches 70.0% BFCL multi-turn vs 41.75% for Qwen3-8B, which shows the size of the gain from tool-specific fine-tuning (although the xLAM licence itself is non-commercial). — [BFCL csv](https://gorilla.cs.berkeley.edu/data_overall.csv)
- RC-GRPO (arXiv 2602.03025) is RL training for multi-turn tool-calling agents (title only; numbers not checked). — [arXiv 2602.03025](https://arxiv.org/pdf/2602.03025)

### Inferences
- Keep the tool list per request small: route by module first (HR, CRM, tasks and so on), then expose 5-20 tools. This limits the tool-count degradation, which is likely but unmeasured here.
- Fine-tuning a permissive base (Qwen3.5-9B or 27B, Apache-2.0) with LoRA on logged real calls, including Egyptian/Gulf phrasings, is the only way to get xLAM-like multi-turn gains with a commercial licence.
- Always validate the JSON against the schema and authorisation server-side, then plan → confirm → run. Small models hallucinate actions (Gemma4-E2B acted on non-existent devices 87.2% of the time).

### Gaps
- I found no head-to-head numbers on how much constrained decoding raises BFCL scores for specific models.

## 4. Serving stack (vLLM, SGLang, llama.cpp, Ollama…) and tool-call parsers

### Takeaway
For multi-user production, use vLLM or SGLang on Linux (WSL2 or a Linux box). Both expose an OpenAI-compatible API with model-specific tool parsers; Qwen3.5/3.6 use `--tool-call-parser qwen3_coder` plus `--reasoning-parser qwen3`. Ollama is engine-limited for concurrency: one source measured 38-41 tok/s on Ollama vs 58.7 tok/s on another engine for the same model.

### Cited Findings
- vLLM for Qwen3.5: `--reasoning-parser qwen3 --enable-auto-tool-choice --tool-call-parser qwen3_coder`, optional MTP speculative decoding `--speculative-config '{"method":"qwen3_next_mtp","num_speculative_tokens":2}'`, `--language-model-only` for text-only. SGLang: `--reasoning-parser qwen3 --tool-call-parser qwen3_coder`, MTP via `--speculative-algo NEXTN`. — [HF Qwen3.5-27B](https://huggingface.co/Qwen/Qwen3.5-27B)
- Qwen3.6 has native tool calling with the `qwen3_coder` parser in SGLang. — [SGLang Qwen3.6](https://lmsysorg.mintlify.app/cookbook/autoregressive/Qwen/Qwen3.6)
- vLLM v0.16 on an RTX PRO 6000 Blackwell (Qwen3-VL-30B-A3B): 7,844 tok/s aggregate at 128 concurrent requests (+20.5% over v0.15.1's 6,508), and 3,446 tok/s at 32 concurrent. — [joshua8.ai](https://joshua8.ai/vllm-v016-blackwell-throughput-benchmark/)
- Qwen3.6-27B FP8 on 1× RTX PRO 6000: peak 189.3 tok/s system throughput at 5 concurrent requests, 1K context, falling to ~23 tok/s at 128K context. — [millstoneai](https://www.millstoneai.com/inference-benchmark/qwen3-6-27b-fp8-1x-rtx-pro-6000-blackwell)
- A 35B-A3B MoE was 1.7-2× faster than a dense 27B on the same GPU (e.g., 2,332 vs 1,369.8 tok/s at 16 req/s). — [Medium: vLLM or Ollama on Blackwell](https://allenkuo.medium.com/vllm-or-ollama-on-blackwell-benchmarks-landmines-and-what-agents-actually-need-5dc539bb28ef) (snippet-level; not fetched in full)
- NVFP4 on Qwen3-32B gave ~2× BF16 throughput on vLLM with no measurable loss on GPQA-Diamond or ARC. — [jarvislabs](https://jarvislabs.ai/blog/nvfp4-rtxpro-6000)
- DGX Spark gpt-oss-120b: ~58.7 tok/s decode on one engine vs 38-41 tok/s on Ollama. — [computingforgeeks](https://computingforgeeks.com/dgx-spark-vs-strix-halo-vs-mac-studio/)
- Avoid ReAct/stop-word templates with Qwen Thinking models. — [d-central.tech](https://d-central.tech/local-llm-agent-capability/)

### Inferences
- On Windows, llama.cpp (llama-server, which supports GBNF/JSON-schema grammars) or LM Studio are fine for one machine and a few users. For 50-500 users, run vLLM/SGLang on Linux with continuous batching. The .NET app then calls an OpenAI-compatible endpoint, so the engine can be swapped without code changes.
- Prefer MoE (35B-A3B class) for concurrency and dense 27B for the hardest multi-step planning. Both are Apache-2.0.

### Gaps
- I found no measured Windows-native vLLM figures. TensorRT-LLM and LM Studio concurrency numbers were not found.

## 5. Hardware sizing, prices, and users served

### Takeaway
A single RTX PRO 6000 Blackwell (96 GB; ~$7.9-10.9K per one roundup) running vLLM can serve a 27B-35B Qwen in FP8/NVFP4. It delivers thousands of aggregate tok/s with an MoE at 32-128 concurrent requests, but only ~190 tok/s on a dense 27B FP8 at 5 concurrent requests. Unified-memory boxes (DGX Spark $6,950, Strix Halo ~$3.2-4K, Mac Studio M3 Ultra ~$4-8K) do ~50-70 tok/s single-stream on gpt-oss-120b. They suit a pilot or a few users, not hundreds.

### Cited Findings
- RTX PRO 6000 Blackwell price listed as $7,900-$10,900 (roundup about 130 days old). — [vrlatech](https://vrlatech.com/gpu-benchmark-ai-llm-2026/). ~8,425 tok/s on a 30B model with vLLM, ≈1.8× a single RTX 5090 (setup unspecified). — same source
- Throughput figures as in §4: 7,844 tok/s at 128 concurrent (30B-A3B); 189 tok/s at 5 concurrent (dense 27B FP8, 1K context). — [joshua8.ai](https://joshua8.ai/vllm-v016-blackwell-throughput-benchmark/); [millstoneai](https://www.millstoneai.com/inference-benchmark/qwen3-6-27b-fp8-1x-rtx-pro-6000-blackwell)
- DGX Spark 128 GB: list price $6,950 since 2026-10-02 (launched at $3,999); partner systems ~$7-9K. gpt-oss-120b MXFP4: ~58.7 tok/s decode and ~2,444 tok/s prefill. — [computingforgeeks](https://computingforgeeks.com/dgx-spark-vs-strix-halo-vs-mac-studio/); [Medium DGX Spark review](https://medium.com/@ayeshha2398/nvidia-dgx-spark-review-2026-3-999-became-6-950-is-it-still-worth-it-b7d2c0f3ba43)
- AMD Strix Halo 128 GB: gpt-oss-120b 49-55 tok/s (ROCm 49.0, Vulkan 54.5), much slower prefill. Prices from ~$3,199; a Corsair unit at $3,999.99. A normal x86 PC that runs Windows or Linux. — [computingforgeeks](https://computingforgeeks.com/dgx-spark-vs-strix-halo-vs-mac-studio/)
- Mac Studio M3 Ultra: gpt-oss-120b ~54-86 tok/s depending on the test; ~$4K (28-core) to $6-8K+ configurations. — [computingforgeeks](https://computingforgeeks.com/dgx-spark-vs-strix-halo-vs-mac-studio/); [aimultiple](https://aimultiple.com/dgx-spark-alternatives)
- Devstral Small 2 (24B) runs on a single RTX 4090 or a 32 GB Mac. GLM-4.5-Air (106B-A12B) needs multi-GPU or a heavily quantized large GPU. Kimi K2.6 (1T MoE) needs a serious multi-GPU rig. — [d-central.tech](https://d-central.tech/local-llm-agent-capability/)

### Inferences (sizing arithmetic; not from a single source)
- Weights VRAM ≈ parameters × bytes per weight: 27B ≈ 54 GB BF16, ~27-29 GB FP8/Q8, ~15-17 GB at 4-bit (AWQ/NVFP4/Q4_K_M). 35B-A3B ≈ 18-20 GB at 4-bit, 35-37 GB at FP8. 122B-A10B ≈ 61-70 GB at 4-bit. Add the KV cache per concurrent session; Qwen3.5's hybrid Gated-DeltaNet layout (only 1 in 4 layers is full attention, 4 KV heads) keeps that cache small.
- Concurrency: an agent turn with ~500 output tokens at ~20 tok/s per user requires ~25 s. Using the 3,446 tok/s at 32 concurrent figure (MoE), one RTX PRO 6000 sustains ~30-100 *simultaneously generating* requests. Because most of 500 *logged-in* users are idle, that is roughly 300-1,000 active users per GPU for an MoE. For a dense 27B, plan for 2-4 GPUs for the same load. Validate with the platform's own traces.
- Staged path: (1) now, Qwen3.5/3.6-35B-A3B or -27B at 4-bit on one 24-32 GB card (RTX 4090/5090) with vLLM in WSL2/Linux; this fixes the RAM exhaustion by moving inference off system RAM. (2) For 50-500 users, 1-2× RTX PRO 6000 (96 GB) running FP8/NVFP4 MoE plus a dense 27B planner. (3) For more, a 4-8 GPU server (H100/H200/L40S) for the 122B-A10B or GLM-4.x class.

### Gaps
- I found no verified 2026 prices for the RTX 5090, L40S, H100/H200 or MI300. The RTX PRO 6000 price is about 130 days old.
- No benchmark ties concurrent users to a latency SLO for these models; in-house load tests are required.
- No Arabic-specific tokenization efficiency numbers were found. Arabic may cost more tokens per word, which would affect throughput.
