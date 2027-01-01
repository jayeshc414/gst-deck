# The online demo in a container, for Render or any other host. It holds made-up data only. Steps: docs/DEPLOY.md
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1
WORKDIR /src
# The packages first, so that they are fetched again only when the list changes.
COPY Directory.Build.props ./
COPY src/GstDeck.Core/*.csproj src/GstDeck.Core/
COPY src/GstDeck.Data/*.csproj src/GstDeck.Data/
COPY src/GstDeck.Web/*.csproj src/GstDeck.Web/
COPY tools/GstDeck.Samples/*.csproj tools/GstDeck.Samples/
RUN dotnet restore tools/GstDeck.Samples && dotnet restore src/GstDeck.Web --use-current-runtime -p:PublishReadyToRun=true
COPY . .
# Compiled ahead for this processor, because a free host has little of it and the demo wakes up often.
RUN dotnet publish src/GstDeck.Web -c Release --use-current-runtime --no-self-contained -p:PublishReadyToRun=true -o /app
# The made-up firm is prepared here, so that a start only has to copy it.
RUN dotnet run --project tools/GstDeck.Samples -c Release -- demo /app/demo

# A small image without a shell, and the app does not run as root.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra
WORKDIR /app
COPY --from=build /app .
ENV DEMO=true ASPNETCORE_HTTP_PORTS= DOTNET_gcServer=0 DOTNET_TieredPGO=0
EXPOSE 10000
ENTRYPOINT ["dotnet", "GstDeck.Web.dll"]
