#See https://aka.ms/customizecontainer to learn how to customize your debug container and how Visual Studio uses this Dockerfile to build your images for faster debugging.

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS base

#####################
#PUPPETEER RECIPE 
#####################
RUN apt-get update && apt-get install -y chromium --no-install-recommends --allow-downgrades fonts-ipafont-gothic fonts-wqy-zenhei fonts-thai-tlwg fonts-kacst fonts-freefont-ttf
######################
#END PUPPETEER RECIPE
######################
ENV PUPPETEER_EXECUTABLE_PATH "/usr/bin/chromium"

USER app
WORKDIR /app

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["nuget.config", "."]
COPY ["TelegramMultiBot/TelegramMultiBot.csproj", "TelegramMultiBot/"]
COPY ["TelegramMultiBot.Database/TelegramMultiBot.Database.csproj", "TelegramMultiBot.Database/"]
COPY ["TelegramMultiBot.Core/TelegramMultiBot.Core.csproj", "TelegramMultiBot.Core/"]
COPY ["TelegramMultiBot.Svitlo/TelegramMultiBot.Svitlo.csproj", "TelegramMultiBot.Svitlo/"]
COPY ["VideoDownloader/VideoDownloader.csproj", "VideoDownloader/"]
RUN dotnet restore "./TelegramMultiBot/TelegramMultiBot.csproj"
COPY . .
WORKDIR "/src/TelegramMultiBot"
RUN dotnet build "./TelegramMultiBot.csproj" -c $BUILD_CONFIGURATION -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./TelegramMultiBot.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "TelegramMultiBot.dll"]