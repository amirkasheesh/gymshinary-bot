ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0@sha256:aff8e56307cc2389d1b07d60a2d9512402361d445be6e24630e1edf89ae50bcd
ARG RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0@sha256:e4f02c02f087efd118ac2d279306df7ef2c686945dd9e42e53a5666564830cd7
FROM ${SDK_IMAGE} AS build
WORKDIR /src
COPY global.json gymshinary-bot.sln ./
COPY src/Gymshinary.Bot/Gymshinary.Bot.csproj src/Gymshinary.Bot/
RUN dotnet restore src/Gymshinary.Bot/Gymshinary.Bot.csproj
COPY src/ src/
RUN dotnet publish src/Gymshinary.Bot/Gymshinary.Bot.csproj -c Release --no-restore -o /out /p:UseAppHost=false
FROM ${RUNTIME_IMAGE} AS app
USER root
RUN apt-get update && apt-get upgrade -y --no-install-recommends && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /out/ ./
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080 DOTNET_EnableDiagnostics=0
EXPOSE 8080
ENTRYPOINT ["dotnet", "Gymshinary.Bot.dll"]
FROM build AS verification-build
COPY tools/Gymshinary.VerificationHost/ tools/Gymshinary.VerificationHost/
RUN dotnet publish tools/Gymshinary.VerificationHost/Gymshinary.VerificationHost.csproj -c Release -o /verification-out /p:UseAppHost=false
FROM app AS verification
COPY --from=verification-build /verification-out/ ./
ENTRYPOINT ["dotnet", "Gymshinary.VerificationHost.dll"]
FROM app AS production
