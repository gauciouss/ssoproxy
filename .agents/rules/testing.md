---
description: Workspace unit testing conventions, file locations, and traceability rules for ssoproxy (.NET xUnit/Moq) and target-web3 (Nuxt 3 Vitest).
---

# Unit Testing Rules

## 1. Document vs. Code Separation
* **Test Case Specifications (What to test)**: Maintain in `docs/testing/<feature-slug>-test-cases.md` using [docs/testing/_template.md](../../docs/testing/_template.md). Every test case (`TC-xx`) must trace back to a requirement (`REQ-xx` / `AC-xx`) or business rule (`BR-xx`).
* **Executable Test Code**:
  * **Backend (`.NET 8`)**: Place in `ssoproxy.Tests/` using **xUnit** + **Moq** (e.g., `<TargetClass>Tests.cs`).
  * **Frontend (`target-web3`)**: Place in `target-web3/tests/` using **Vitest** (`*.spec.ts` / `*.test.ts`).

## 2. Test Authoring Standards
* Follow **Arrange / Act / Assert (AAA)** structure cleanly.
* Cover at minimum:
  1. Happy path (`AC-xx`)
  2. Business rule violations and expected `GDException` / `GDExCode`
  3. Edge cases (null/empty inputs, expired tokens, boundary pagination values, regex bypass/security edges)
* Never rely on live Redis, live SQL Server, or external HTTP endpoints in unit tests—mock `IRedisDatabase`, repositories, and HTTP clients instead.
* Never hardcode real secrets or production credentials in test fixtures.

## 3. Verification Requirement
* Before marking a feature or bug fix complete, run the relevant test suite (`dotnet test ssoproxy.Tests/ssoproxy.Tests.csproj` and/or `cd target-web3 && npm test`) and update the execution summary and case statuses in `docs/testing/<feature-slug>-test-cases.md`.
