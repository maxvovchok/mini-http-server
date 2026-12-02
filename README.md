# MiniHttpServer

HTTP/1.1-сервер на C# (.NET 9) – лабораторний цикл з дисципліни «Технології розроблення програмного забезпечення», тема №2.
Автор: Максим Вовчок, ІА-з41.

## Можливості

- приймання з'єднань TcpListener, два режими обробки: потік на з'єднання або асинхронний; обмеження кількості з'єднань (503);
- розбір запитів HTTP/1.1 з перевіркою формату (400, 413, 431, 501, 505), форми `application/x-www-form-urlencoded`;
- віртуальні хости, статичні файли (MIME, ETag, Last-Modified, 304, gzip), перенаправлення 301/302/307/308, захист від `/../`;
- сторінки chtml: `@вираз`, `@if/else if/else`, `@foreach`, `@include`, коментарі; кеш розібраних сторінок;
- журнал і статистика запитів у SQLite, `/server-status` (JSON);
- адмін-панель `/admin`: стан сервера (запуск, пауза, перезапуск), сайти, перенаправлення, журнал з фільтром, статистика, події, вузли P2P, налаштування;
- однорангова мережа серверів: виявлення вузлів, статистика мережі, видача файлів з інших вузлів.

Шаблони: Repository, State, Builder, Factory Method, Mediator, Composite (+ Interpreter у виразах chtml).

## Запуск

```bash
dotnet build
dotnet test
dotnet run --project src/HttpServer.App -- serve --port 8080      # http://127.0.0.1:8080/, адмін-панель /admin
tools/demo_traffic.sh                                             # демонстраційні запити
tools/p2p_demo.sh start                                           # мережа з трьох вузлів (8081–8083)
```

Інші команди: `demo-db [файл.db]` – демонстрація репозиторіїв, `chtml-tree [файл.chtml]` – дерево вузлів сторінки.
Параметри `serve`: `--db`, `--port`, `--mode AsyncEvent|ThreadPerConnection`, `--node`, `--peer-port`, `--peers адреса:порт,…`, `--www каталог`.

## Структура

| Каталог | Вміст |
|---|---|
| `src/HttpServer.Core` | Http (запит, відповідь, Builder), Server (хост, State, Factory Method, Mediator), Chtml (Composite), P2P, Admin |
| `src/HttpServer.Data` | SQLite-репозиторії |
| `src/HttpServer.App` | консольний застосунок |
| `tests/HttpServer.Tests` | xUnit-тести (60) |
| `www/` | демонстраційні сайти |
| `tools/` | скрипти демонстрації |

Етапи розробки позначено тегами `lab2` … `lab9`.
