# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY PageRank-Crawler/PageRank-Crawler.csproj PageRank-Crawler/
COPY docs/phase-1-mappings.tsv docs/phase-2-mappings.tsv docs/
RUN dotnet restore PageRank-Crawler/PageRank-Crawler.csproj
COPY PageRank-Crawler/ PageRank-Crawler/
RUN dotnet publish PageRank-Crawler/PageRank-Crawler.csproj -c Release -o /out

FROM mcr.microsoft.com/dotnet/runtime:11.0
ARG TARGETARCH
ARG CHROME_VERSION=159.0.8154.112
ENV CHROME_PATH=/usr/bin/chrome
ENV PAGERANK_Neo4j__Enabled=false
RUN apt-get update \
    && apt-get install -y --no-install-recommends \
        ca-certificates \
        curl \
        unzip \
        fonts-liberation \
        fonts-noto-color-emoji \
        libgdiplus \
        libasound2t64 \
        libatk-bridge2.0-0 \
        libatk1.0-0 \
        libatspi2.0-0 \
        libcairo2 \
        libcups2 \
        libdbus-1-3 \
        libdrm2 \
        libgbm1 \
        libglib2.0-0 \
        libnspr4 \
        libnss3 \
        libpango-1.0-0 \
        libx11-6 \
        libxcb1 \
        libxcomposite1 \
        libxdamage1 \
        libxext6 \
        libxfixes3 \
        libxkbcommon0 \
        libxrandr2 \
    && rm -rf /var/lib/apt/lists/* \
    && chrome_platform="$([ "$TARGETARCH" = "arm64" ] && echo linux-arm64 || echo linux64)" \
    && chrome_dir="$([ "$TARGETARCH" = "arm64" ] && echo chrome-linux-arm64 || echo chrome-linux64)" \
    && curl -fsSL -o /tmp/chrome.zip "https://storage.googleapis.com/chrome-for-testing-public/${CHROME_VERSION}/${chrome_platform}/${chrome_dir}.zip" \
    && unzip -q /tmp/chrome.zip -d /opt \
    && ln -sf "/opt/${chrome_dir}/chrome" /usr/bin/chrome \
    && rm /tmp/chrome.zip \
    && useradd --create-home --uid 10001 crawler \
    && mkdir -p /app/logs /data/runs /data/logs \
    && chown -R crawler:crawler /app/logs /data
WORKDIR /data
COPY --from=build /out /app
COPY docker-entrypoint.sh /usr/local/bin/docker-entrypoint.sh
RUN chmod 0755 /usr/local/bin/docker-entrypoint.sh
ENTRYPOINT ["/usr/local/bin/docker-entrypoint.sh", "dotnet", "/app/PageRank-Crawler.dll"]
