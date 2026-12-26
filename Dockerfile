# Збирання: docker build -t minihttpserver .
# Запуск:   docker run -d -p 8080:8080 -v mhs-data:/data -e MHS_ADMIN_PASSWORD=Пароль123 minihttpserver
FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src
COPY HttpServer.sln ./
COPY src/ src/
COPY tests/ tests/
RUN dotnet restore
RUN dotnet test --no-restore -c Release
RUN dotnet publish src/HttpServer.App -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/runtime:9.0
WORKDIR /app
COPY --from=build /app ./
COPY www/ www/
ENV MHS_DB=/data/server.db
VOLUME /data
EXPOSE 8080
ENTRYPOINT ["dotnet", "HttpServer.App.dll", "serve", "--bind", "0.0.0.0", "--port", "8080"]
