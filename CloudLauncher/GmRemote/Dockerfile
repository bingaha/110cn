ARG RUNTIME=mcr.microsoft.com/dotnet/aspnet:10.0
FROM ${RUNTIME}
WORKDIR /app/gw
COPY . .
ENTRYPOINT ["dotnet", "HF100.CloudGateway.dll"]
