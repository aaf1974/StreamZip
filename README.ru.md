# RemoteZipStream

[![.NET Build & Test](https://github.com/aaf1974/streamzip/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/aaf1974/streamzip/actions/workflows/ci.yml)

[English](README.md) | **Русский**

Чтение удалённых ZIP/ZIP64 архивов через HTTP Range-запросы (.NET 8, только BCL).

## Статус

В разработке:
Итерация 2.5: Закрытие долгов итераций 1b и 2 (транспортный gate)
**Итерация 3.**: Сквозной сценарий: чтение хвоста + поиск EOCD

## Установка

*(В разработке)* После завершения MVP библиотека будет доступна в виде NuGet-пакета.

## Примеры использования

Примеры кода будут размещены в директории [`samples/`](samples/).

## Документация

- [Инженерный отчёт v3.0](docs/internal/ai-doc/research-v3.0.md) — исследование и обоснования.
- [Дорожная карта](docs/internal/ai-doc/roadmap.md) — дорожная карта реализации (планирование, итерации).
- [Спецификация](docs/internal/ai-doc/spec.md) — контракты и инварианты.
- [Ограничения](docs/internal/ai-doc/constraints.md) — что библиотека не делает.
- [Журнал итераций](docs/internal/ai-doc/iterations/) — история решений.

### Тестовые фикстуры

MVP ZIP-фикстуры, а также инструкции по их генерации и проверке описаны в [tests/fixtures/README.md](tests/fixtures/README.md).

## Лицензия

Проект распространяется бесплатно с открытым исходным кодом по лицензии [MIT](LICENSE).

