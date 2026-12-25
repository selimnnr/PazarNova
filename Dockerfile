FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG APP=Store
WORKDIR /src
COPY Directory.Build.props .
COPY src/Domain/Domain.csproj src/Domain/
COPY src/Application/Application.csproj src/Application/
COPY src/Infrastructure/Infrastructure.csproj src/Infrastructure/
COPY src/Store/Store.csproj src/Store/
COPY src/Payments/Payments.csproj src/Payments/
RUN dotnet restore src/$APP/$APP.csproj
COPY src ./src
RUN dotnet publish src/$APP -c Release --no-restore -o /out -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
ARG APP_VERSION=local
ENV App__Version=${APP_VERSION}
WORKDIR /app
COPY --from=build /out .
RUN mkdir -p /app/data/keys /app/data/media && chown -R app:app /app/data
USER app
ENTRYPOINT ["dotnet"]
CMD ["Store.dll"]
