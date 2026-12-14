# AI Narration Director (trial) — short design

Date: 2026-12-07 · Status: approved by user (chat) · Scope: backend only

## Intent
Pillar 01 (Performance / AI Story Director) of Google Doc v1.3. The current narration preview (Gate 0 variant B)
builds its TTS direction from `NarrationDirection` — a deterministic rule set with 4 keyword moods. The user wants an
expressive single narrator where Gemini reads the scene and directs how each segment is told. This is a **trial**:
behind its own flag, default off.

## Goals
- Gemini writes a per-segment direction (emotion, pace, pauses, emphasis words, dialogue tone) from the segment and its scene.
- TTS still reads the exact segment text in one call with one voice; only the direction source changes.
- Any failure falls back to the existing rule-based `NarrationDirection`; preview never fails because of the director.
- Record which direction was used (`ai` / `rule`) on the preview asset for comparison.

## Non-goals
- Children's default audio (they keep hearing raw TTS unless a creator accepts the preview replacement — existing flow).
- Per-sentence synthesis + stitching (approach 2), inline emotion tags (approach 3), multi-voice radio drama.
- UI changes, migrations, new external providers.

## Anti-goals
- Any change to the words spoken (the text sent to TTS stays the canonical segment).
- Story content or child data leaking beyond what `IMediaOutboundPrivacyGuard` allows.

## Approaches considered
1. **Gemini director, one TTS call per segment** — chosen. Replaces the weakest part (keyword rules), reuses the whole pipeline.
2. Director per beat, synthesize each beat and stitch — more variation, 5–10x calls, seams, re-alignment. Deferred.
3. Inline emotion tags in one call — highest risk of inserted/changed words (model 2.5 already failed Gate 0 on fidelity). Deferred.

## Design
- `INarrationDirector` (Application, MediaGeneration/Interfaces): `Task<NarrationDirectorResult?> DirectAsync(NarrationDirectorRequest, ct)`.
  Request: segment text, scene text, isFirstScene, isLastScene. Null result = unavailable.
- `GeminiNarrationDirector` (Infrastructure/AI), modelled on `GeminiIllustrationBeatPlanner`: `gemini-3.8-flash` via Vertex/Gemini,
  privacy guard before sending, returns JSON `{emotion, pace, pauses, emphasis[], dialogueTone}`.
- `NarrationDirection.FromPlan(...)` (Application): validates and renders the plan into a Vietnamese direction ≤ 400 chars:
  each field trimmed and length-capped, control/quote/bracket characters removed, emphasis kept only when it occurs verbatim
  (normalized) in the segment, at most 3. Empty plan → null (fallback).
- `MediaGenerationService.NarrationDirectionForAsync`: when `EnableAiNarrationDirector` is on, ask the director; on null/invalid/exception
  (except cancellation) use the rule-based direction. Returns direction + source.
- Preview asset `ValidationResultJson` gets `narrationDirectionSource` and `narrationDirection` after a successful preview TTS.
- New flag `AI:MediaGeneration:EnableAiNarrationDirector` (default false); only effective with `EnableNarrationPreview`.

## Builder's calls
- One director call per segment (with whole scene as context) rather than per story: preview is generated per segment in the worker, no cache needed.
  Trade-off: possible inconsistency between scenes.
- Director timeout uses Gemini options timeout; any non-cancellation exception → rule fallback, logged without story text.

## Verification
- Unit tests: plan rendering/validation, fallback when the director returns null/throws, flag off keeps rule-based direction.
- Local run on story 101: create a narration preview, compare with raw audio, inspect stored direction/source.
