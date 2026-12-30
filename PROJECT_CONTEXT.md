# Project Context — ZipStream

> **Purpose**: Single entry point for AI assistants and new engineers. References canonical documents without duplicating them.
> **Status**: Updated after each iteration (alongside `spec.md`).

---

## 1. Overview

`ZipStream` is a .NET library for reading remote ZIP/ZIP64 archives over HTTP Range (`206 Partial Content`). Built on **.NET 8 (C# 12)** using **BCL only**, with zero external runtime dependencies.

- **Goals**: O(1) memory footprint, minimal HTTP round-trips, true async (no sync-over-async), and CORS compatibility (browser/WASM).
- **Out of scope**: No prepended data, multi-disk archives, encryption, or compression methods other than Store (`0`) and Deflate (`8`). Entry names are decoded strictly as UTF-8 regardless of CP437. Full list: [`constraints.md`](docs/internal/project-doc/constraints.md).

---

## 2. Architecture (High-Level)

Transport → Structure Parser → `ZipEntryStream` → Public API.

| Layer | Components | Status | Reference |
|---|---|---|---|
| Transport | `HttpRangeStream`, `IRemoteFile`, `RemoteZipOptions` | ✅ Iterations 1a–2.5 | [`spec.md`](docs/internal/project-doc/spec.md) ("HttpRangeStream") |
| Structure Parser | `ZipEndOfCentralDirectory`, `Zip64EndOfCentralDirectoryLocator`, `Zip64EndOfCentralDirectory`, `CentralDirectoryReader`, `LocalFileHeaderReader`, `Zip64ExtraField` | 🔄 Iteration 4 | [`spec.md`](docs/internal/project-doc/spec.md) ("ZIP Structure Parser") |
| Decompression | `BoundedReadOnlyStream`, `ZipEntryStream` | ⏳ Iteration 5 | [`roadmap.md`](docs/internal/project-doc/roadmap.md) ("Iteration 5") |
| Public API | `RemoteZipArchive`, `RemoteZipEntry`, `RemoteZipStatistics` | ⏳ Iteration 6 | [`roadmap.md`](docs/internal/project-doc/roadmap.md) ("Iteration 6") |

---

## 3. Document Map

| Document | Purpose | Version / Status |
|---|---|---|
| [`spec.md`](docs/internal/project-doc/spec.md) | Contract: API surface, invariants, semantics | v2.0 (Iteration 4) |
| [`constraints.md`](docs/internal/project-doc/constraints.md) | Constraints: what is excluded and why | v2.0 (Iteration 4) |
| [`conventions.md`](docs/internal/project-doc/conventions.md) | Code & test rules (AAA, `DisplayName`, `[Theory]`, `TestTraits`) | v1.0 |
| [`roadmap.md`](docs/internal/project-doc/roadmap.md) | Execution plan: 10 vertical iterations + 2.5 | v4.0 |
| [`research-v3.1.md`](docs/internal/project-doc/research-v3.1.md) | Research: architectural rationale | v3.1 |
| [`iterations/`](docs/internal/project-doc/iterations/) | Iteration logs (deliverables, decisions, risks) | 01a, 01b, 02, 02.5, 03, 04 |
| [`manifest.json`](tests/fixtures/mvp/manifest.json) | Golden metadata values for MVP test fixtures | v1 |

---

## 4. Dependencies & Restrictions

- **Runtime**: .NET 8 BCL only. Zero NuGet packages allowed in `src/ZipStream`.
- **Dev/Test**: xUnit, `Microsoft.AspNetCore.App` (only in `tests/StubZipKestrelServer` via `FrameworkReference`), `BenchmarkDotNet` (Iteration 9).
- **Strictly Forbidden**: EF Core, MediatR, Moq, FluentAssertions, Newtonsoft.Json, SharpCompress, `System.IO.Compression.ZipArchive` (see [`constraints.md`](docs/internal/project-doc/constraints.md)).

---

## 5. Key Constraints

See [`constraints.md`](docs/internal/project-doc/constraints.md) for the complete list of architectural and protocol invariants (HTTP Range fallback, `Accept-Encoding: identity`, HTTP `416` handling, Data Descriptor resolution, ZIP64 extra field order, UTF-8 decoding, and CRC32 validation).

---

## 6. Coding & Testing Conventions

See [`conventions.md`](docs/internal/project-doc/conventions.md) for the complete list of rules. Critical baseline:
- All code, identifiers, XML docs, and inline comments must be written strictly in **English**.
- `Nullable=enable`, `LangVersion=12`, `TreatWarningsAsErrors=true`.

---

## 7. Current State

- **Completed**: Iterations 1a, 1b, 2, 2.5, 3.
- **In Progress**: Iteration 4 (ZIP / ZIP64 structure parser).
- **Latest Git Tag**: `iteration-3`.
- **Verification**: Run `dotnet test` to verify all unit and integration suites pass.

---

## 8. AI Workflow

1. **Iteration Entry Prompt** — [`roadmap.md`](docs/internal/project-doc/roadmap.md) (Section 1.1).
2. **Iteration Exit Prompt** — [`roadmap.md`](docs/internal/project-doc/roadmap.md) (Section 1.2).
3. **Mandatory Context** — [`conventions.md`](docs/internal/project-doc/conventions.md), [`constraints.md`](docs/internal/project-doc/constraints.md), and [`spec.md`](docs/internal/project-doc/spec.md).
4. **Reference Context** — [`research-v3.1.md`](docs/internal/project-doc/research-v3.1.md).
