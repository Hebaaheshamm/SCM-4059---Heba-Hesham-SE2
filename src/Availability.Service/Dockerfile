FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/Availability.Service/Availability.Service.csproj -c Release -o /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /out .
ENV Grpc__Port=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Availability.Service.dll"]
