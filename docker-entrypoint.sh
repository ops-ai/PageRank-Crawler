#!/bin/sh
set -eu

if [ "$(id -u)" -eq 0 ]; then
    mkdir -p /data/runs /data/logs /app/logs
    # Bind mounts hide the image /data ownership. World-writable lets UID 10001
    # create crawl output on Linux hosts whose docker-out directory is 755.
    chmod -R a+rwX /data
    chmod 0777 /app/logs
    export HOME=/home/crawler
    export USER=crawler
    exec setpriv --reuid=crawler --regid=crawler --init-groups -- "$@"
fi

exec "$@"
