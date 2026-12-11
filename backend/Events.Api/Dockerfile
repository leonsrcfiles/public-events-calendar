# The API and the daily bot job (same image, run with --run-bot). Built by .github/workflows/deploy.yml.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Events.Api.csproj ./
RUN dotnet restore
COPY . ./
RUN dotnet publish -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app ./
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
# Run as the image's non-root user.
USER $APP_UID
ENTRYPOINT ["dotnet", "Events.Api.dll"]
