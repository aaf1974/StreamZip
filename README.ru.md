# RemoteZipStream

[![.NET Build & Test](https://github.com/aaf1974/streamzip/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/aaf1974/streamzip/actions/workflows/ci.yml)

[English](README.md) | **Русский**

Чтение удалённых ZIP/ZIP64 архивов через HTTP Range-запросы (.NET 8, только BCL).

## Статус

Проект находится в активной разработке (MVP).

- [x] **Итерации 1–2.5:** HTTP Range-транспорт, тестовый корпус фикстур и закрытие транспортного gate
- [x] **Итерация 3:** Сквозной сценарий — чтение хвоста архива и поиск EOCD
- [ ] **Итерация 4 (текущая):** Парсер структур ZIP / ZIP64 (EOCD, CD, LFH)
- [ ] **Итерации 5–6:** Потоковое чтение (`ZipEntryStream`), публичный API и пакетное чтение
- [ ] **Итерации 7–10:** Обработка edge-cases, бенчмарки и релиз

## Установка

*(В разработке)* После завершения MVP библиотека будет доступна в виде NuGet-пакета.

## Примеры использования

Примеры кода будут размещены в директории [`samples/`](samples/).

## Документация

- [Инженерный отчёт v3.1](docs/internal/project-doc/research-v3.1.md) — исследование и обоснования.
- [Дорожная карта](docs/internal/project-doc/roadmap.md) — дорожная карта реализации (планирование, итерации).
- [Спецификация](docs/internal/project-doc/spec.md) — контракты и инварианты.
- [Ограничения](docs/internal/project-doc/constraints.md) — что библиотека не делает.
- [Журнал итераций](docs/internal/project-doc/iterations/) — история решений.

### Тестовые фикстуры

MVP ZIP-фикстуры, а также инструкции по их генерации и проверке описаны в [tests/fixtures/README.md](tests/fixtures/README.md).

## Лицензия

Проект распространяется бесплатно с открытым исходным кодом по лицензии [MIT](LICENSE).

