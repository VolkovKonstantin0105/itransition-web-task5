FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY ["FivethTaskItransition/FivethTaskItransition.csproj", "FivethTaskItransition/"]
RUN dotnet restore "FivethTaskItransition/FivethTaskItransition.csproj"

COPY . .
WORKDIR "/src/FivethTaskItransition"
RUN dotnet publish -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "FivethTaskItransition.dll"]