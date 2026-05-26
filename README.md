# BetStrike - Sistema de Integração de Apostas

Microserviços .NET 8 com Docker Compose.

## Requisitos

- **Docker Desktop** (Windows/Mac) ou Docker Engine + Docker Compose (Linux)
- **Git** (para clonar)
- **dotnet 8 SDK** (apenas para desenvolvimento local sem Docker)

## Como Executar

### Opção 1: Com Docker Compose (Recomendado)

```bash
# Na raiz do projeto
cd IntegracaoSistemas1-main-Ricky

# Iniciar todos os serviços
docker-compose up -d

# Aguardar que os serviços estejam prontos (~30 segundos)
# Ver logs
docker-compose logs -f
```

### Opção 2: Desenvolvimento Local (.NET CLI)

```bash
cd IntegracaoSistemas1-main-Ricky

# Restaurar dependências
dotnet restore

# Build da solução
dotnet build

# Executar cada serviço (em terminais diferentes):
dotnet run --project BetStrike.Betting.API
dotnet run --project BetStrike.Results.API
dotnet run --project BetStrike.AsyncWorker
dotnet run --project BetStrike.Analytics
```

## Serviços

| Serviço | Porta | Descrição |
|---------|-------|-----------|
| **Betting API** | 5000 | API de apostas |
| **Results API** | 5001 | API de resultados |
| **Analytics** | 5002 | API de análise |
| **Grafana** | 3000 | Dashboard de monitorização |
| **Prometheus** | 9090 | Métricas |
| **RabbitMQ** | 15672 | Queue management UI |
| **Kafka** | 9092 | Event streaming |
| **SQL Server** | 1433 | Base de dados |

## URLs de Acesso

- **Betting API**: http://localhost:5000
- **Results API**: http://localhost:5001
- **Analytics**: http://localhost:5002
- **Grafana**: http://localhost:3000 (admin/admin)
- **RabbitMQ**: http://localhost:15672 (guest/guest)
- **Prometheus**: http://localhost:9090

## Estrutura do Projeto

```
IntegracaoSistemas1-main-Ricky/
├── BetStrike.Betting.API/         # API de apostas
├── BetStrike.Results.API/         # API de resultados
├── BetStrike.AsyncWorker/         # Worker assíncrono
├── BetStrike.Analytics/           # Serviço de analytics
├── BetStrike.Common/              # Código compartilhado
├── BetStrike.DataGenerator/       # Gerador de dados
├── BetStrike.Simulator/           # Simulador
├── docker-compose.yml             # Orquestração
├── prometheus.yml                 # Config Prometheus
└── grafana-dashboard.json         # Dashboard Grafana
```

## Parar os Serviços

```bash
docker-compose down

# Remover volumes (limpar dados)
docker-compose down -v
```

## Troubleshooting

### Portas já em uso
```bash
# Verificar o que está usando a porta
netstat -ano | findstr :5000  # Windows
lsof -i :5000                 # Mac/Linux

# Mudar portas no docker-compose.yml
```

### SQL Server não inicializa
```bash
# Aumentar timeout no docker-compose.yml
# Seção sqlserver > healthcheck > retries (aumentar para 20)
```

### Limpar tudo e recomeçar
```bash
docker-compose down -v
docker system prune -a
docker-compose up -d
```

## Desenvolvimento

### Adicionar nova dependência
```bash
cd [projeto]
dotnet add package [Nome.Pacote]
```

### Criar migration de BD
```bash
dotnet ef migrations add [NomeMigration] --project BetStrike.Betting.API
```

### Aplicar migrations
```bash
dotnet ef database update --project BetStrike.Betting.API
```
