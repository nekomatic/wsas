FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
USER $APP_UID
WORKDIR /app
EXPOSE 8080
ENV ASPNETCORE_HTTP_PORTS=8080

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /repo
COPY ["src/Directory.Packages.props", "src/"]
COPY ["src/nuget.config", "src/"]
COPY ["src/WSAS.Common/WSAS.Common.csproj", "src/WSAS.Common/"]
COPY ["src/WSAS.Core/WSAS.Core.csproj", "src/WSAS.Core/"]
COPY ["src/WSAS.Service/WSAS.Service.csproj", "src/WSAS.Service/"]
RUN dotnet restore "./src/WSAS.Service/WSAS.Service.csproj"
COPY ["src/WSAS.Common/", "src/WSAS.Common/"]
COPY ["src/WSAS.Core/", "src/WSAS.Core/"]
COPY ["src/WSAS.Service/", "src/WSAS.Service/"]
WORKDIR "/repo/src/WSAS.Service"
RUN dotnet build "./WSAS.Service.csproj" -c $BUILD_CONFIGURATION -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./WSAS.Service.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "WSAS.Service.dll"]
