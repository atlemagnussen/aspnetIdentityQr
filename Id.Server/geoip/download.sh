#!/bin/sh
# Downloads the free DB-IP Lite databases (CC BY 4.0, https://db-ip.com) next to this script:
# dbip-city-lite.mmdb (city, region, country, coordinates) and dbip-asn-lite.mmdb (network operator).
# They're published monthly; early in a month the new one may not be out yet, so fall back to last month.
# Used by Id.Server/Containerfile and for local runs. The .mmdb files are not in git.
set -eu
cd "$(dirname "$0")"
this_month=$(date -u +%Y-%m)
last_month=$(date -u -d "$(date -u +%Y-%m-15) -1 month" +%Y-%m)
for db in city asn; do
    for month in "$this_month" "$last_month"; do
        if curl -fsSL -o "dbip-$db-lite.mmdb.gz" "https://download.db-ip.com/free/dbip-$db-lite-$month.mmdb.gz"; then
            gunzip -f "dbip-$db-lite.mmdb.gz"
            echo "dbip-$db-lite.mmdb: $month"
            break
        fi
    done
    test -s "dbip-$db-lite.mmdb"
done
