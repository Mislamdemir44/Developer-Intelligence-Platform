FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY DeveloperIntelligencePlatform.sln ./
COPY src/Dip.Analysis/Dip.Analysis.csproj src/Dip.Analysis/
COPY src/Dip.Api/Dip.Api.csproj src/Dip.Api/
COPY tests/Dip.Analysis.Tests/Dip.Analysis.Tests.csproj tests/Dip.Analysis.Tests/
RUN dotnet restore
COPY . .
RUN dotnet test tests/Dip.Analysis.Tests -c Release --no-restore
RUN dotnet publish src/Dip.Api -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:8080
RUN mkdir -p /keys && chown app:app /keys
# the official image ships a non-root "app" user
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "Dip.Api.dll"]
