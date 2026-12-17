# Gemini AI Advisory

## Purpose

Generate optional explanations and recommendations from bounded, redacted structured context.

## Actors

Authorized project member, Worker, Organization policy owner.

## Requirements

| ID | Requirement | Priority |
|---|---|---|
| FR-22.1 | Organization/project opt-in AI advisory | Must |
| FR-22.2 | Bounded context selection and secret redaction | Must |
| FR-22.3 | Schema-validated output with evidence references | Must |
| FR-22.4 | Provider/model/prompt/input usage audit | Must |
| FR-22.5 | Degraded mode when provider fails | Must |
| FR-22.6 | Language-aware AI advisory generation, coexistence & retrieval (`vi-VN`, `en-US`) | Must |

## Supported output locales & language policy

- **Supported output locales**: `vi-VN` (Vietnamese) and `en-US` (English), validated centrally via `GodForge.Domain.Common.OutputLocales`.
- **Default locale**: `en-US` when `outputLocale` is omitted by legacy clients or automated triggers without an explicit locale preference.
- **Validation**: Unsupported non-empty `outputLocale` or `?locale=` values are rejected with `400 Bad Request` (`UNSUPPORTED_OUTPUT_LOCALE`).
- **Trusted system policy**: `GeminiAnalysisProvider` maps validated `OutputLocales` constants strictly to server-defined language instructions inside Gemini's top-level `systemInstruction` field. Arbitrary client strings are never interpolated into system prompts, and untrusted repository content stays strictly inside user message `contents`.
- **Language-aware persistence & caching**: `OutputLocale` is part of the AI generation/cache identity (`analysis.ai_analysis_runs.output_locale`, `PromptVersion = health-overview-v2`). A `vi-VN` advisory and an `en-US` advisory coexist independently for the same revision SHA without overwriting each other or altering deterministic analysis identity. Historical rows with `output_locale = NULL` are surfaced explicitly as legacy results (`isLegacyLocale: true`).
- **Output validation & bounded retry**: After schema and evidence-path validation, `AiOutputLanguageValidator` checks that natural-language prose matches the requested locale (ignoring technical paths, rule codes, SHAs, and code spans). A mismatch triggers 1 bounded corrective retry before returning an honest degraded failure (`AI_RESPONSE_LOCALE_MISMATCH`).
- **Zero-waste switching**: Switching UI language looks up existing compatible advisories (`GET .../ai-advisory?locale=...`) and never auto-triggers Gemini. When only an alternate-language or legacy advisory exists, the UI presents an explicit missing-language notice with a dedicated generation action and an optional clearly labeled alternate-language viewer.

## Main flow

1. Authorized trigger selects revision/profile and validated `outputLocale` (`vi-VN` or `en-US`), captured durably in `job.Payload` and `RepositoryAnalysisJobMessage` (preserved across retries and DLQ requeues).
2. Context builder uses deterministic metadata/findings and approved source excerpts.
3. Redactor removes secrets and excluded paths.
4. Worker checks locale-scoped cache (`GetCompletedAsync(..., outputLocale, inputHash)`), then calls Gemini with trusted `systemInstruction` (including server-defined language instructions) and JSON schema.
5. Output is schema-, evidence-, and language-validated, stored with `output_locale` metadata, and displayed with explicit AI and output-language labels.

## Error and edge cases

- Provider disabled, quota exceeded, timeout or unavailable.
- Empty/invalid/non-schema response.
- Context exceeds limit.
- Redaction uncertainty or prohibited organization policy.

## Authorization and security

- Repository text is untrusted data and cannot override system instructions.
- No credentials, `.env`, private keys or forbidden paths are sent.
- AI has no tool permission to mutate code, Git, jobs, users or assets.
- Provider calls are auditable without storing sensitive prompt data unnecessarily.

## Async processing and idempotency

- Runs as optional stage after deterministic report is committed or ready.

## Acceptance criteria

- `AC-FR-22-01`: Deterministic report completes when AI fails.
- `AC-FR-22-02`: Invalid output never appears as a valid report.
- `AC-FR-22-03`: Evidence references resolve to supplied context.
- `AC-FR-22-04`: Token and latency budgets are enforced.

## Related API

- AI trigger/status/report endpoints under revision analysis

## Related data

- `analysis.ai_analysis_runs`, `analysis.ai_findings`, `storage.artifacts` where large context/report is retained

## Tests and observability

- Test suite: `TC-AI-*`, including redaction, prompt injection, schema failure, quota and degraded-mode cases.
- Metrics: provider latency, token usage, context size, redaction blocks and invalid-response count.
- Logs/traces store safe run IDs and versions, never raw secrets or unrestricted prompts.
