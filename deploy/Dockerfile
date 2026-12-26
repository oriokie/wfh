FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json ./
COPY Workforce/ Workforce/
# Restore must see the .razor files, or .NET leaves out the Blazor script and pages never load.
RUN dotnet publish Workforce/Workforce.csproj -c Release -o /publish \
    && test -s /publish/wwwroot/_framework/blazor.web.js

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /publish ./
# The key ring signs cookies and encrypts downloads. Mount a volume here.
RUN install -d -o app -g app -m 700 /home/app/.aspnet /home/app/.aspnet/DataProtection-Keys
ENV ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_HTTP_PORTS=8080
USER app
EXPOSE 8080
ENTRYPOINT ["dotnet", "Workforce.dll"]
