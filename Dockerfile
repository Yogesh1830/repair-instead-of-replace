FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY backend/ ./
RUN rm -rf bin obj && dotnet publish RepairApi.csproj -c Release -o /out

FROM mcr.microsoft.com/dotnet/aspnet:11.0
WORKDIR /app
COPY index.html repair.html dashboard.html about.html technicians.html technician-login.html customer-login.html ./
COPY css/ ./css/
COPY js/ ./js/
WORKDIR /app/backend
COPY --from=build /out ./
ENV HOST=0.0.0.0 PORT=10000 TZ=Asia/Kolkata
EXPOSE 10000
ENTRYPOINT ["dotnet", "RepairApi.dll"]
