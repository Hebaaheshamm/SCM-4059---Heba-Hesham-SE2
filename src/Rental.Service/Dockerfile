FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/Rental.Service/Rental.Service.csproj -c Release -o /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /out .
ENV Http__Port=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Rental.Service.dll"]
