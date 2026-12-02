# --- build ---------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first so the layer is cached as long as project files don't change.
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/Ragnarok.Domain/Ragnarok.Domain.csproj src/Ragnarok.Domain/
COPY src/Ragnarok.Application/Ragnarok.Application.csproj src/Ragnarok.Application/
COPY src/Ragnarok.Infrastructure/Ragnarok.Infrastructure.csproj src/Ragnarok.Infrastructure/
COPY src/Ragnarok.Web/Ragnarok.Web.csproj src/Ragnarok.Web/
RUN dotnet restore src/Ragnarok.Web/Ragnarok.Web.csproj

COPY src/ src/
RUN dotnet publish src/Ragnarok.Web/Ragnarok.Web.csproj -c Release -o /app --no-restore

# --- runtime -------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime

# Poppler (pdftotext, pdftoppm) and Tesseract with German and English language data.
# HTTPS and retries: plain-HTTP access to archive.ubuntu.com from CI runners is regularly
# throttled or times out (port 80), which broke builds that had not changed.
RUN sed -i 's|http://archive.ubuntu.com|https://archive.ubuntu.com|g; s|http://security.ubuntu.com|https://security.ubuntu.com|g' \
        /etc/apt/sources.list.d/ubuntu.sources \
    && apt-get -o Acquire::Retries=5 -o Acquire::https::Timeout=30 update \
    && apt-get -o Acquire::Retries=5 install -y --no-install-recommends poppler-utils tesseract-ocr tesseract-ocr-deu tesseract-ocr-eng curl tzdata \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app
COPY --from=build /app .

RUN mkdir -p /data && chown "$APP_UID" /data
USER $APP_UID

ENV ASPNETCORE_URLS=http://+:8080 \
    Storage__DataDirectory=/data

EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 \
    CMD curl -fsS http://localhost:8080/health/live || exit 1

ENTRYPOINT ["dotnet", "Ragnarok.Web.dll"]
