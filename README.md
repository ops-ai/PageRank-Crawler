# PageRank-Crawler

Web scraper using Chrome via Puppeteer to crawl a website and create a multi-graph containing nodes for each page and keyword of relevance, and links between pages and page-keywords.
The goal of the project is to create a tool to evaluate the structure of a website and evaluate how appropriate the structure is to the intent of the site.

## Prerequisites (Mac)

- [Docker Desktop](https://www.docker.com/products/docker-desktop/)
- [.NET 11 SDK](https://dotnet.microsoft.com/download)
- [Google Chrome](https://www.google.com/chrome/) installed in `/Applications`
- Optional, for Excel column auto-fit: `brew install mono-libgdiplus`

## Start Neo4j (Docker)

From the repo root:

```bash
docker compose up -d
```

This starts **Neo4j 4.4 Community** with **APOC** and **Graph Data Science (GDS)** plugins.

| Setting | Value |
|---------|-------|
| Browser | http://localhost:7474 |
| Bolt | `bolt://localhost:7687` |
| User | `neo4j` |
| Password | `P@ssw0rd1` |

Wait until healthy:

```bash
docker compose ps
```

Stop / reset:

```bash
docker compose down          # keep data
docker compose down -v       # wipe volumes
```

## Run the crawler

1. Add keywords (one per line) to `PageRank-Crawler/keywords.txt`
2. Build and run with a seed URL:

```bash
dotnet run --project PageRank-Crawler -- https://example.com
```

The crawler connects over Bolt, scrapes with your local Chrome, writes the graph to Neo4j, computes PageRank via GDS, and writes an Excel report (`{hostname}.xlsx`).

## Neo4j

Uses Neo4j **4.4** (ARM-friendly on Apple Silicon) with Bolt via Neo4jClient. APOC and GDS are installed automatically by Docker.

### Example / useful queries

Export all data into a csv

    CALL apoc.export.csv.all("first.csv", {})

Get stats on what's in the database

    CALL apoc.meta.stats()
    YIELD nodeCount, relCount, labels, relTypesCount
    RETURN nodeCount, relCount, labels, relTypesCount;

Get a few Page -> Keyword relationships to see what they look like

    MATCH (n)-[:KEYUSED]->(s) RETURN n,s limit 50
    
![page to keyword relationships in neo4j](/Pages-to-keywords.png "Page to Keyword Relationships")

Get a list of keywords, their total score, and the number of pages they appear on, ordered by total score descending

    MATCH (p:Page)-[keyw:KEYUSED]->(k:Keyword) RETURN k.Keyword, SUM(keyw.Score), COUNT(p) order by SUM(keyw.Score) desc

Get a list of pages and count of inbound links

    MATCH ()-[l:LINKS]->(p:Page) RETURN p.Url, COUNT(l) 

Get a list of pages and count of outbound links

    MATCH (p:Page)-[l:LINKS]->() RETURN p.Url, COUNT(l) 

Get a list of keywords, total score and number of pages they're found on

    MATCH (p:Page)-[keyw:KEYUSED]->(k:Keyword) RETURN k.Keyword,SUM(keyw.Score), COUNT(p)

Get a list of keywords found in alt attributes of images, total score and number of pages they're found on

    MATCH (p:Page)-[keyw:KEYUSED{Type:'img'}]->(k:Keyword) RETURN k.Keyword,SUM(keyw.Score), COUNT(p) 

Get a list of keywords found in anchor tags, total score and number of pages they're found on

    MATCH (p:Page)-[keyw:KEYUSED{Type:'a'}]->(k:Keyword) RETURN k.Keyword,SUM(keyw.Score), COUNT(p) 

### Calculate page rank

Create a named graph called pagerank out of our Page nodes and LINKS relationships

    CALL gds.graph.project(
      'pagerank',
      'Page',
      'LINKS'
    )

Stream PageRank scores

    CALL gds.pageRank.stream('pagerank')
    YIELD nodeId, score
    RETURN gds.util.asNode(nodeId).Url AS name, score
    ORDER BY score DESC, name ASC

Or read scores written onto Page nodes (what the crawler does):

    MATCH (p:Page)
    RETURN p.Url, p.PageRank
    ORDER BY p.PageRank DESC

## Use cases so far
The crawler has led me to understand how I was accidentally creating 20*40! (20 times 40 factorial) number of pages via links while I was just trying to filter some stuff on a few pages.. thus search engines were scraping the same thing to exhaustion instead of scraping the valuable content on the site
