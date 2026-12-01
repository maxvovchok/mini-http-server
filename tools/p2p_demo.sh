#!/usr/bin/env bash
# Демонстрація однорангової мережі з трьох серверів (ЛР9). Запускати з кореня репозиторію після dotnet build.
#   node-a: HTTP 8081, P2P 9091, знає лише node-b      (сайт www/main)
#   node-b: HTTP 8082, P2P 9092, знає лише node-c      (сайт www/p2p/node-b)
#   node-c: HTTP 8083, P2P 9093, нікого не знає        (сайт www/p2p/node-c)
# Використання: tools/p2p_demo.sh start|stop   (БД і журнали – у каталозі ${P2P_DIR:-/tmp/p2p-demo})
DIR="${P2P_DIR:-/tmp/p2p-demo}"
APP="dotnet src/HttpServer.App/bin/Debug/net9.0/HttpServer.App.dll"
case "$1" in
  start)
    mkdir -p "$DIR"; rm -f "$DIR"/*.db* "$DIR"/*.log
    $APP serve --db "$DIR/c.db" --port 8083 --node node-c --peer-port 9093 --www www/p2p/node-c > "$DIR/node-c.log" 2>&1 & echo $! > "$DIR/c.pid"
    $APP serve --db "$DIR/b.db" --port 8082 --node node-b --peer-port 9092 --peers 127.0.0.1:9093 --www www/p2p/node-b > "$DIR/node-b.log" 2>&1 & echo $! > "$DIR/b.pid"
    $APP serve --db "$DIR/a.db" --port 8081 --node node-a --peer-port 9091 --peers 127.0.0.1:9092 > "$DIR/node-a.log" 2>&1 & echo $! > "$DIR/a.pid"
    for p in 8081 8082 8083; do for i in $(seq 1 60); do curl -s -o /dev/null "http://127.0.0.1:$p/admin" && break; sleep 0.3; done; done
    echo "запущено: node-a :8081, node-b :8082, node-c :8083" ;;
  stop)
    for n in a b c; do [ -f "$DIR/$n.pid" ] && kill "$(cat "$DIR/$n.pid")" 2>/dev/null; done; sleep 1; echo "зупинено" ;;
esac
