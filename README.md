# RemoteZipStream

[![.NET Build & Test](https://github.com/aaf1974/streamzip/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/aaf1974/streamzip/actions/workflows/ci.yml)

Чтение удалённых ZIP/ZIP64 архивов через HTTP Range-запросы (.NET 8, только BCL).

## Статус

В разработке. Итерация 1a: MVP транспорта.

## Документация

- [Инженерный отчёт v3.0](docs/internal/ai-doc/research-v3.0.md) — исследование и обоснования.
- [Дорожная карта](docs/internal/ai-doc/roadmap.md) - дорожная карта реализации (планирование, итерации)
- [Спецификация](docs/internal/ai-doc/spec.md) — контракты и инварианты.
- [Ограничения](docs/internal/ai-doc/constraints.md) — что библиотека не делает.
- [Журнал итераций](docs/internal/ai-doc/iterations/) — история решений.

## Сборка

```bash
dotnet build
dotnet test
```
