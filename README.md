# RemoteZipStream

[![.NET Build & Test](https://github.com/aaf1974/streamzip/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/aaf1974/streamzip/actions/workflows/ci.yml)

**English** | [Русский](README.ru.md)

Reading remote ZIP/ZIP64 archives via HTTP Range requests (.NET 8, BCL only).

## Status

In development:
Iteration 2.5: Transport
**Iteration 3**: End-to-End Scenario — Reading the Tail and Locating EOCD

## Installation

*(Coming soon)* The library will be available via NuGet once the MVP is completed.

## Usage

Code examples will be available in the [`samples/`](samples/) directory.

## Documentation

*Note: Internal documentation is currently written in Russian.*

- [Engineering Report v3.0](docs/internal/ai-doc/research-v3.0.md) *(in Russian)* — research and rationale.
- [Roadmap](docs/internal/ai-doc/roadmap.md) *(in Russian)* — implementation roadmap (planning, iterations).
- [Specification](docs/internal/ai-doc/spec.md) *(in Russian)* — contracts and invariants.
- [Constraints](docs/internal/ai-doc/constraints.md) *(in Russian)* — what the library does not do.
- [Iteration Log](docs/internal/ai-doc/iterations/) *(in Russian)* — decision history.

### Test fixtures

MVP ZIP fixtures and instructions for generating and verifying them are
documented in [tests/fixtures/README.md](tests/fixtures/README.md).

## License

This project is free and open-source software licensed under the [MIT License](LICENSE).

