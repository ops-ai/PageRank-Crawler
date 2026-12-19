# Review and prune Neo4j history

Use `graph-retention` as a standalone maintenance command. Crawls and Search Console imports never prune old graphs. Nothing is deleted by default.

## Preview one scope

Configure the authorized [Neo4j connection](../README.md#neo4j) as for crawling. Supply credentials through the existing environment settings. An example for a production environment label is shown below.

```bash
export PAGERANK_Neo4j__Enabled=true
export PAGERANK_Neo4j__Environment=production
export PAGERANK_Neo4j__KeepCompleted=5
dotnet run --project PageRank-Crawler -- graph-retention https://example.com production
```

Supply the exact stored HTTP(S) origin, including any nondefault port and excluding the trailing slash. The second argument must match the configured environment. Set a positive integer with `Neo4j:KeepCompleted` or override it with `--keep`. Omitting both fails. Other sites, other environments, incomplete runs and legacy unscoped history are excluded.

The read-only preview lists each complete run's ID, UTC capture time and disposition, then total candidate runs, nodes (including run markers) and relationships. Newest captures come first. Ties use descending ordinal run ID. The newest complete crawl is always kept. When no runs expire, there is no apply hash.

## Apply a reviewed preview

Back up the database and confirm recovery procedures first. Schedule a quiet window and stop other writers, including crawls and Search Console refreshes. Use an account that can see the **entire** graph. Hidden nodes or relationships make an ownership check unreliable. Check the configured endpoint, site, environment, keep count, IDs and counts. For example, to keep the last three complete runs, preview again with that count.

```bash
dotnet run --project PageRank-Crawler -- graph-retention https://example.com production --keep 3
# Only after review, replace the placeholder with the exact uppercase hash printed above.
dotnet run --project PageRank-Crawler -- graph-retention https://example.com production --keep 3 --apply '<preview-hash>'
```

Apply checks the endpoint, scope, policy, complete run history and candidate graph contents against the preview hash. It takes write locks, validates ownership and deletes only reviewed relationships and nodes in a single transaction. A stale hash, unexpected schema, duplicate ownership, malformed capture time or foreign relationship blocks deletion. Investigate and preview again. An old hash cannot authorize a later batch. Preview again after a lost response, even if the command reported a connection error. The server may already have committed.

The hash identifies graph state. It does not grant database access, expire with time or provide a backup. Retention checks the crawler's marker fields, property types, node identities and relationship endpoints. A URL-only page can be a legitimate placeholder. A captured page must have the full capture record. Search Console updates may supply sparse fields. Foreign data that exactly reproduces the crawler's schema and uses its run IDs cannot be distinguished from crawler data. Reserve those IDs for the crawler and avoid pruning a database where another writer may reuse them. The transaction does not prevent another client from inserting new nodes. Large graphs can require substantial time, memory and transaction log space. There is no automatic batching, retry or undo. Local files and GDS projections are untouched.

## Disposable integration check

Use a separate empty Neo4j 4.4 instance on a loopback Bolt port other than 7687. Set `PAGERANK_DISPOSABLE_RETENTION_BOLT` and `PAGERANK_DISPOSABLE_RETENTION_PASSWORD` for the temporary neo4j account. Run `dotnet test PageRank-Crawler.Tests -c Release --filter FullyQualifiedName~GraphRetentionTests`. The fixture writes and removes synthetic graph data. Discard the instance after the test. Never point the fixture at an existing installation.
