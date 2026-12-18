"""Create a synthetic benchmark in a new directory. Requires Python 3."""
import json
from pathlib import Path
import sys

folder = Path(sys.argv[1])
folder.mkdir()
pairs = []
for split in ("temporal", "site"):
    root = f"https://{split}.example/"
    for day in (1, 11, 21):
        pages, links = {root: "Catalogue"}, []

        def link(source, target, region="main"):
            links.append(dict(from_url=source, to=target, region=region, weight=1))

        for i in range(8):
            a, b, c, d = [f"{root}{i}/{letter}" for letter in "ABCD"]
            for url in (a, b, c, d):
                pages[url] = f"Topic{i} Protocol{i}"
                link(root, url, "nav")
            link(a, b)
            link(b, c)
            link(d, b)
            if day >= 11:
                link(a, c)
            if day >= 21:
                link(d, c)
        rows = [dict(url=url, title=title, statusCode=200, indexable=True,
                     linkExtractionLimitReached=False,
                     outboundLinks=sum(edge["from_url"] == url for edge in links))
                for url, title in pages.items()]
        for edge in links:
            edge["from"] = edge.pop("from_url")
        snapshot = dict(host=f"{split}.example", startUrl=root,
                        crawledAt=f"2026-01-{day:02d}T00:00:00Z", pages=rows, links=links)
        path = f"{split}-{day}.json"
        (folder / path).write_text(json.dumps(snapshot), encoding="utf-8")
        if day > 1:
            pairs.append(dict(split=split, earlier=f"{split}-{day - 10}.json", later=path))

(folder / "manifest.json").write_text(json.dumps(dict(synthetic=True, pairs=pairs)), encoding="utf-8")
