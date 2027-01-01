"""Cold Python process, in-memory DuckDB, four explicit typed CSV inputs."""
import sys

import duckdb

QUERY = """
SELECT bucket, count(*), sum(quantity * cents)
FROM read_csv(?, header=true, auto_detect=false, delim=',',
              columns={'bucket':'INTEGER','status':'INTEGER','quantity':'INTEGER','cents':'INTEGER'})
WHERE status = 1
GROUP BY bucket
ORDER BY bucket
"""

if len(sys.argv) != 5 and sys.argv[1:] != ["--runtime"]:
    raise SystemExit(2)
with duckdb.connect(config={"threads": 1, "memory_limit": "256MB"}) as db:
    if sys.argv[1:] == ["--runtime"]:
        print(duckdb.__version__, *db.execute("SELECT current_setting('threads'), current_setting('memory_limit')").fetchone())
        raise SystemExit(0)
    for key, count, revenue in db.execute(QUERY, [sys.argv[1:]]).fetchall():
        print(key, count, revenue, sep=",")
