FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
USER $APP_UID
WORKDIR /app
EXPOSE 8080
ENV ASPNETCORE_HTTP_PORTS=8080

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["WSAS.Common/WSAS.Common.csproj", "WSAS.Common/"]
COPY ["WSAS.Core/WSAS.Core.csproj", "WSAS.Core/"]
COPY ["WSAS.Service/WSAS.Service.csproj", "WSAS.Service/"]
RUN dotnet restore "./WSAS.Service/WSAS.Service.csproj"
COPY . .
WORKDIR "/src/WSAS.Service"
RUN dotnet build "./WSAS.Service.csproj" -c $BUILD_CONFIGURATION -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./WSAS.Service.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "WSAS.Service.dll"]