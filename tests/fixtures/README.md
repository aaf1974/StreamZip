# MVP ZIP fixtures

Этот каталог содержит ZIP-фикстуры для тестирования `HttpRangeStream` в рамках итерации 1b проекта ZipStream.

Фикстуры предназначены для проверки чтения ZIP-структур и HTTP Range-сценариев. Они не образуют набор архивов для полноценного тестирования извлечения файлов.

## Состав

Сгенерированные архивы находятся в `tests/fixtures/mvp/`.

| Файл | Назначение |
|---|---|
| `ordinary-stored.zip` | Обычный ZIP с методом Stored (без сжатия) |
| `ordinary-deflate.zip` | Обычный ZIP с методом Deflate |
| `comment-64k.zip` | ZIP с комментарием максимального допустимого размера — 65 535 байт |
| `zip64-synthetic.zip` | Синтетическая ZIP64-фикстура с объявленным размером распакованных данных больше 4 GiB |
| `manifest.json` | Эталонные метаданные и смещения для всех фикстур |

## Требования

Для генерации требуется Python 3.10 или новее. Используются только стандартные модули Python (`json`, `struct`, `zlib`, `pathlib`); сторонние пакеты не нужны.

## Генерация фикстур

Команды выполняются из корневого каталога репозитория.

Linux / macOS:

```bash
python3 tests/fixtures/generate_mvp_fixtures.py
```

Windows:

```powershell
py -3 tests/fixtures/generate_mvp_fixtures.py
```

Скрипт создаёт `tests/fixtures/mvp/`, записывает ZIP-архивы и формирует `manifest.json`. При повторном запуске файлы перезаписываются.

Генератор формирует ZIP-структуры непосредственно через `struct`, а Deflate payload — с помощью raw Deflate (`zlib` с `wbits=-15`). Это позволяет контролировать точные поля заголовков, размеры и смещения.

## Синтетическая ZIP64-фикстура

`zip64-synthetic.zip` — синтетический артефакт для тестирования транспортного доступа и чтения ZIP64-метаданных. Он не предназначен для распаковки.

В Local File Header и Central Directory:

- 32-битные поля `CompressedSize` и `UncompressedSize` установлены в `0xFFFFFFFF`;
- соответствующие 64-битные значения находятся в Extra Field с ID `0x0001`;
- объявленный `UncompressedSize` равен `4 294 967 419` байтам (4 GiB + 123 байта).

Фактический Deflate payload при этом небольшой: 45 байт исходных данных и 47 байт сжатых данных. CRC32 (`0x4E0E02F4`) вычислен по фактическим исходным байтам payload, а не по синтетическому размеру.

**Важно:** это не полноценный извлекаемый ZIP-архив. Несоответствие между объявленным размером распакованных данных и фактическим payload сделано намеренно. Не используйте эту фикстуру для проверки распаковки, CRC после распаковки или фактического чтения 4 GiB данных.

Создание ZIP64-архива с реально записанными данными размером более 4 GiB потребовало бы соответствующего дискового пространства и времени. Для MVP-корпуса используется компактная синтетическая фикстура. Она собирается вручную, поскольку стандартные высокоуровневые средства вроде `.NET System.IO.Compression` не предназначены для произвольного конструирования таких тестовых метаданных.

## Manifest

`mvp/manifest.json` содержит эталонные значения. Все смещения отсчитываются от начала архива, с нулевой базы, в байтах.

| Поле | Описание |
|---|---|
| `DataOffset` | Смещение начала File Data |
| `CompressedSize` | Размер сжатых данных |
| `UncompressedSize` | Объявленный размер данных после распаковки |
| `Crc32` | CRC32 содержимого (в ZIP64 synthetic — фактического небольшого payload) |
| `LocalHeaderOffset` | Смещение Local File Header |
| `OffsetOfCD` | Смещение начала Central Directory |
| `SizeOfCD` | Размер Central Directory |

Для ZIP64 дополнительно указаны `ActualPayloadLength`, `Zip64EndOfCentralDirectoryOffset`, `synthetic`, `extractable` и поясняющее поле `note`.

Manifest следует считать эталонным источником ожидаемых значений для тестов, чтобы не дублировать константы в нескольких местах.

## Ручная верификация

Обычные ZIP можно дополнительно проверить внешними утилитами Info-ZIP и 7-Zip.

```bash
unzip -v tests/fixtures/mvp/ordinary-stored.zip
unzip -v tests/fixtures/mvp/ordinary-deflate.zip
unzip -v tests/fixtures/mvp/comment-64k.zip

zipinfo -v tests/fixtures/mvp/ordinary-stored.zip
zipinfo -v tests/fixtures/mvp/ordinary-deflate.zip
zipinfo -v tests/fixtures/mvp/comment-64k.zip

7z l -slt tests/fixtures/mvp/ordinary-stored.zip
7z l -slt tests/fixtures/mvp/ordinary-deflate.zip
7z l -slt tests/fixtures/mvp/comment-64k.zip
```

Для синтетической ZIP64-фикстуры можно посмотреть, как её интерпретирует 7-Zip:

```bash
7z l -slt tests/fixtures/mvp/zip64-synthetic.zip
```

Результат для ZIP64 может различаться между версиями утилит: предупреждение о повреждении или невозможности извлечения ожидаемо из-за намеренно синтетического размера. Успешная распаковка не является критерием корректности этой фикстуры.

Для проверки ZIP64-метаданных необходимо проверять байты архива: значения `0xFFFFFFFF` в 32-битных полях Local File Header и Central Directory, а также соответствующие 64-битные значения в Extra Field `0x0001`. Вывод утилиты сам по себе не заменяет такую проверку.

## Эталонные значения

Значения приведены для быстрой ручной сверки и должны совпадать с `mvp/manifest.json`.

| Архив | DataOffset | CompressedSize | UncompressedSize | CRC32 | LocalHeaderOffset | OffsetOfCD | SizeOfCD |
|---|---:|---:|---:|---|---:|---:|---:|
| `ordinary-stored.zip` | 46 | 69 | 69 | `0x72FCFDCA` | 0 | 115 | 62 |
| `ordinary-deflate.zip` | 47 | 53 | 1248 | `0x04F04FCB` | 0 | 100 | 63 |
| `comment-64k.zip` | 47 | 48 | 48 | `0xA5E86C35` | 0 | 95 | 63 |
| `zip64-synthetic.zip` | 65 | 47 | 4 294 967 419 | `0x4E0E02F4` | 0 | 112 | 81 |

Дополнительные значения:

- `comment-64k.zip`: длина комментария — 65 535 байт.
- `zip64-synthetic.zip`: фактическая длина исходного payload — 45 байт.
- `zip64-synthetic.zip`: смещение ZIP64 End of Central Directory — 193.

## Использование в тестах

- `ordinary-stored.zip` — чтение ZIP без сжатия.
- `ordinary-deflate.zip` — чтение ZIP со сжатыми данными.
- `comment-64k.zip` — поиск EOCD и обработка максимального ZIP-комментария.
- `zip64-synthetic.zip` — чтение ZIP64-метаданных, больших объявленных размеров и транспортный доступ к соответствующим диапазонам.

Синтетическая ZIP64-фикстура не предназначена для тестирования извлечения содержимого. Полноценные сценарии ZIP64-парсера относятся к итерации разработки парсера.
