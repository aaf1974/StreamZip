# RemoteZipStream

[![.NET Build & Test](https://github.com/aaf1974/streamzip/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/aaf1974/streamzip/actions/workflows/ci.yml)

**English** | [Русский](README.ru.md)

Reading remote ZIP/ZIP64 archives via HTTP Range requests (.NET 8, BCL only).

## Status

The project is under active development (MVP).

- [x] **Iterations 1–2.5:** HTTP Range transport, test fixture corpus, and closing the transport gate
- [x] **Iteration 3:** End-to-end scenario — reading the archive tail and locating EOCD
- [ ] **Iteration 4 (current):** ZIP / ZIP64 structure parser (EOCD, CD, LFH)
- [ ] **Iterations 5–6:** Streaming reads (`ZipEntryStream`), public API, and batch reading
- [ ] **Iterations 7–10:** Edge-case handling, benchmarks, and release

## Installation

*(In development)* Once the MVP is complete, the library will be available as a NuGet package.

## Usage Examples

Code samples will be placed in the [`samples/`](samples/) directory.

## Documentation

- [Engineering Report v3.1](docs/internal/project-doc/research-v3.1.md) — research and design rationale.
- [Roadmap](docs/internal/project-doc/roadmap.md) — implementation roadmap (planning and iterations).
- [Specification](docs/internal/project-doc/spec.md) — contracts and invariants.
- [Constraints](docs/internal/project-doc/constraints.md) — what the library does not do.
- [Iteration Log](docs/internal/project-doc/iterations/) — decision history.

### Test fixtures

MVP ZIP fixtures and instructions for generating and verifying them are
documented in [tests/fixtures/README.md](tests/fixtures/README.md).

## License

This project is free and open-source software licensed under the [MIT License](LICENSE).

