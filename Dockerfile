FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG APP=Store
WORKDIR /src
COPY Directory.Build.props .
COPY src ./src
RUN dotnet publish src/$APP -c Release -o /out -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out .
RUN mkdir -p /app/data && chown app:app /app/data
USER app
ENTRYPOINT ["dotnet"]
CMD ["Store.dll"]
