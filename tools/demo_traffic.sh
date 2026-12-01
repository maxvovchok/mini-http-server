#!/usr/bin/env bash
# Демонстраційне навантаження на запущений сервер: правило перенаправлення, новий сайт через форму
# адмін-панелі, запити з різними кодами відповіді. Використання: tools/demo_traffic.sh [http://127.0.0.1:8080]
B="${1:-http://127.0.0.1:8080}"
for i in $(seq 1 60); do curl -s -o /dev/null "$B/admin" && break; sleep 0.5; done
curl -s -o /dev/null -X POST -d "site=1&from_path=/old-page&to_url=/about.html&status_code=301" "$B/admin/redirects/save"
curl -s -o /dev/null -X POST --data-urlencode "id=0" --data-urlencode "name=Блог" --data-urlencode "host_name=blog.localhost" \
     --data-urlencode "root_path=www/blog" --data-urlencode "default_document=index.chtml" --data-urlencode "is_enabled=1" \
     "$B/admin/sites/save"
for p in / /about.html /style.css /img/logo.svg "/?name=Maksym" /old-page /missing /about.html /style.css / /../secret /img/none.png; do
  curl -s -o /dev/null -w "%{http_code} GET $p\n" --path-as-is "$B$p"
done
curl -s -o /dev/null -w "%{http_code} GET / (Host: docs.localhost)\n" -H "Host: docs.localhost" "$B/"
curl -s -o /dev/null -w "%{http_code} HEAD /about.html\n" -I "$B/about.html"
curl -s -o /dev/null -w "%{http_code} POST /\n" -X POST "$B/"
printf 'BAD REQUEST\r\n\r\n' | nc -w 2 "$(echo "$B" | sed -E 's#http://([^:/]+).*#\1#')" "$(echo "$B" | sed -E 's#.*:([0-9]+).*#\1#')" | head -1
