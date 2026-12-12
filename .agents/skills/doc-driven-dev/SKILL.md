---
name: doc-driven-dev
description: >-
  Guides spec-driven feature development using separated lifecycle documents in docs/
  (requirements, SA, SD, and test cases) before and alongside code implementation.
  Use this skill when the user asks to create, split, update, or develop from
  requirements (PRD), SA, SD, or unit test case documents in this repository.
---

# Document-Driven Development Workflow

Use this workflow to keep functional requirements, system analysis (SA), system design (SD), and test cases cleanly separated with end-to-end traceability (`REQ-xx` -> `UC-xx`/`BR-xx` -> `API-xx`/`DATA-xx` -> `TC-xx`).

## Document Locations & Templates

Always choose a single lowercase kebab-case `<feature-slug>` and place each artifact in its dedicated folder:

1. **Requirements (PRD)**: `docs/requirements/<feature-slug>.md`
   * Template: [docs/requirements/_template.md](../../../docs/requirements/_template.md)
2. **System Analysis (SA)**: `docs/sa/<feature-slug>-sa.md`
   * Template: [docs/sa/_template.md](../../../docs/sa/_template.md)
3. **System Design (SD)**: `docs/sd/<feature-slug>-sd.md`
   * Template: [docs/sd/_template.md](../../../docs/sd/_template.md)
4. **Test Plan & Cases**: `docs/testing/<feature-slug>-test-cases.md`
   * Template: [docs/testing/_template.md](../../../docs/testing/_template.md)
5. **Architecture Decision Record (Optional)**: `docs/adr/NNNN-<decision-slug>.md`
   * Template: [docs/adr/_template.md](../../../docs/adr/_template.md)

## Execution Steps

### Step 1: Clarify & Draft Requirements
1. Read `docs/requirements/_template.md`.
2. Capture intent, goals, non-goals, anti-goals, user stories (`REQ-xx`), and measurable acceptance criteria (`AC-xx`) in `docs/requirements/<feature-slug>.md`.
3. Do not mix implementation details (SQL tables, class names, Redis keys) into the requirements file.

### Step 2: Produce SA (System Analysis)
1. Read `docs/requirements/<feature-slug>.md` and `docs/sa/_template.md`.
2. Document system boundaries, use cases (`UC-xx`), state transitions, business rules (`BR-xx`), security/authorization matrix, and non-functional requirements (`NFR-xx`) in `docs/sa/<feature-slug>-sa.md`.

### Step 3: Produce SD (System Design)
1. Read `DESIGN.md`, `CODING_GUIDELINE.md`, `docs/sa/<feature-slug>-sa.md`, and `docs/sd/_template.md`.
2. Specify concrete architecture choices, affected files, Redis/DB schema (`DATA-xx`), API contracts (`API-xx`), sequence diagrams, `GDException` / `GDExCode` error mappings (`ERR-xx`), and logging/observability hooks in `docs/sd/<feature-slug>-sd.md`.
3. If an architectural choice has significant trade-offs, also record it in `docs/adr/`.

### Step 4: Draft Test Cases & Implement
1. Read `docs/testing/_template.md` and `.agents/rules/testing.md`.
2. Create `docs/testing/<feature-slug>-test-cases.md` mapping every `AC-xx`, `BR-xx`, and `ERR-xx` to concrete test cases (`TC-xx`).
3. Implement production code strictly following `docs/sd/<feature-slug>-sd.md`, `GEMINI.md`, and `DESIGN.md`.
4. Implement executable unit tests in `ssoproxy.Tests/` (xUnit + Moq) and/or `target-web3/tests/` (Vitest).

### Step 5: Verify & Sync Status
1. Run the relevant test suites:
   * Backend: `dotnet test ssoproxy.Tests/ssoproxy.Tests.csproj`
   * Frontend: `cd target-web3 && npm test`
2. Update test case statuses (`✅`) and execution evidence in `docs/testing/<feature-slug>-test-cases.md`.
3. Ensure cross-links across all four documents are valid and no requirement (`REQ-xx`) or acceptance criterion (`AC-xx`) is left uncovered.
