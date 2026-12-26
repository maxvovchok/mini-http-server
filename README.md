# MiniHttpServer

HTTP/1.1-сервер на C# (.NET 9) з chtml-сторінками, адмін-панеллю та одноранговою мережею вузлів – лабораторний цикл і курсова робота з дисципліни «Технології розроблення програмного забезпечення», тема №2.
Автор: Максим Вовчок, ІА-з41.

## Можливості

- приймання з'єднань TcpListener, два режими обробки (Strategy): потік на з'єднання або асинхронний; обмеження кількості з'єднань (503);
- розбір запитів HTTP/1.0 і 1.1 з перевіркою формату (400, 408, 413, 431, 501, 505), форми `application/x-www-form-urlencoded`;
- постійні з'єднання (keep-alive) і конвеєрні запити: `Keep-Alive: timeout, max`, закриття за простоєм;
- віртуальні хости, статичні файли (MIME, ETag, Last-Modified, 304, gzip), часткові відповіді Range (206, 416, If-Range), перенаправлення 301/302/307/308, перелік вмісту каталогу, власні сторінки помилок `errors/{код}.html`, захист від `/../`;
- сторінки chtml: `@вираз`, `@if/else if/else`, `@foreach`, `@include`, коментарі; кеш розібраних сторінок;
- журнал і статистика запитів у SQLite, вивантаження журналу в CSV, автоочищення старих записів, `/server-status` (JSON);
- адмін-панель `/admin`: вхід за логіном і паролем (PBKDF2-SHA256, сесії, блокування підбору пароля), ролі «адміністратор» і «спостерігач», користувачі, стан сервера (запуск, пауза, перезапуск), сайти, перенаправлення, журнал з фільтром, статистика, події, вузли P2P, правила доступу, налаштування;
- конвеєр перевірок запиту (Chain of Responsibility): правила доступу за IP/CIDR → обмеження частоти (429, token bucket) → автентифікація адмін-панелі → стан сервера;
- однорангова мережа серверів: виявлення вузлів, статистика мережі, видача файлів з інших вузлів.

Шаблони: State, Builder, Factory Method, Mediator, Composite (+ Interpreter у виразах chtml), Peer-to-Peer, Chain of Responsibility, Strategy, Repository.

## Запуск

Потрібен .NET 9 SDK.

```bash
dotnet build
dotnet test                                                       # 116 тестів
dotnet run --project src/HttpServer.App -- serve --port 8080 --admin-password Admin2026
# сайт http://127.0.0.1:8080/, адмін-панель http://127.0.0.1:8080/admin (користувач admin)
tools/demo_traffic.sh                                             # демонстраційні запити
tools/p2p_demo.sh start                                           # мережа з трьох вузлів (8081–8083)
```

Без `--admin-password` пароль користувача `admin` створюється випадково під час першого запуску й виводиться в консоль.

Параметри `serve`: `--db файл` (або змінна `MHS_DB`), `--port`, `--bind 127.0.0.1|0.0.0.0`, `--mode AsyncEvent|ThreadPerConnection`, `--admin-password` (або `MHS_ADMIN_PASSWORD`), `--node`, `--peer-port`, `--peers адреса:порт,…`, `--www каталог`.
Інші команди: `demo-db [файл.db]` – демонстрація репозиторіїв, `chtml-tree [файл.chtml]` – дерево вузлів сторінки.

## Розгортання

**Опублікований застосунок:**

```bash
dotnet publish src/HttpServer.App -c Release -o publish && cp -r www publish/
cd publish && dotnet HttpServer.App.dll serve --bind 0.0.0.0 --port 8080
```

**Docker** (БД у томі `/data`):

```bash
docker build -t minihttpserver .
docker run -d -p 8080:8080 -v mhs-data:/data -e MHS_ADMIN_PASSWORD=Admin2026 minihttpserver
# або
docker compose up -d
```

**systemd (Linux):** файл служби – `deploy/minihttpserver.service` (інструкція встановлення – у коментарях файлу).

## Структура

| Каталог | Вміст |
|---|---|
| `src/HttpServer.Core` | Http (запит, читач з'єднання, Builder), Server (хост, State, Strategy, Factory Method, Mediator), Filters (Chain of Responsibility), Security, Chtml (Composite), P2P, Admin |
| `src/HttpServer.Data` | SQLite-репозиторії, схема і міграції |
| `src/HttpServer.App` | консольний застосунок |
| `tests/HttpServer.Tests` | xUnit-тести (116: модульні та наскрізні) |
| `www/` | демонстраційні сайти |
| `tools/` | скрипти демонстрації |
| `deploy/`, `Dockerfile`, `docker-compose.yml` | розгортання |

Етапи розробки лабораторних позначено тегами `lab2` … `lab9`; курсова робота – гілка `kp`.
