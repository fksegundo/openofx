FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY OpenOfx.slnx ./
COPY src/OpenOfx.Core/OpenOfx.Core.csproj src/OpenOfx.Core/
COPY src/OpenOfx.Web/OpenOfx.Web/OpenOfx.Web.csproj src/OpenOfx.Web/OpenOfx.Web/
COPY src/OpenOfx.Web/OpenOfx.Web.Client/OpenOfx.Web.Client.csproj src/OpenOfx.Web/OpenOfx.Web.Client/
RUN dotnet restore src/OpenOfx.Web/OpenOfx.Web/OpenOfx.Web.csproj

COPY src/ src/
RUN dotnet publish src/OpenOfx.Web/OpenOfx.Web/OpenOfx.Web.csproj -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
RUN apt-get update && apt-get install -y --no-install-recommends poppler-utils tesseract-ocr tesseract-ocr-por && rm -rf /var/lib/apt/lists/*
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "OpenOfx.Web.dll"]
