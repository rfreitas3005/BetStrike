# BetStrike - Guia de Execução

## Problemas Identificados e Resolvidos

### 1. **Erro ao carregar jogos (400)**
   - **Causa**: A Results API não conseguia conectar à base de dados "Resultados" porque ela não existia
   - **Solução**: Corrigido DatabaseInitializer.cs da Results API para criar a BD automaticamente

### 2. **Erro 400 ao criar jogo**
   - **Causa**: Mesma causa - BD "Resultados" não estava criada
   - **Solução**: DatabaseInitializer agora cria a BD "Resultados" no startup

### 3. **Jogo fica "Em curso" sem golos/cartões**
   - **Causa**: O `GameSchedulerService` só mudava o estado para 2; a simulação estava no `BetStrike.Simulator` (processo separado, não incluído no Docker)
   - **Solução**: Adicionado `GameSimulationService` na Results API que simula automaticamente jogos em curso

### 4. **RabbitMQ / Prometheus / Grafana vazios**
   - **Causa**: MassTransit estava comentado na Betting API; Prometheus apontava para porta inexistente; Grafana sem provisioning
   - **Solução**: RabbitMQ reativado nas apostas; `prometheus.yml` atualizado; Grafana com datasource e dashboard automáticos

### 5. **Erro ao carregar apostas (500)**
   - **Causa**: Problemas de conectividade entre APIs e base de dados
   - **Solução**: BD "Analytics" não estava sendo criada - criado DatabaseInitializer para Analytics

## Mudanças Realizadas

### 1. BetStrike.Results.API/Services/DatabaseInitializer.cs
   - Adicionado `EnsureDatabaseExistsWithRetry()` para criar BD "Resultados" se não existir
   - Adicionado `OpenWithRetry()` com retry automático
   - Adicionado `EscapeSqlLiteral()` para segurança de SQL

### 2. BetStrike.Analytics/Services/DatabaseInitializer.cs (NOVO)
   - Criado novo ficheiro com inicialização da BD "Analytics"
   - Cria tabelas: AnalyticsGames, MetricsWindow, Alerts
   - Implementa retry com backoff exponencial

### 3. BetStrike.Analytics/Program.cs
   - Adicionado `AddSingleton<DatabaseInitializer>()`
   - Adicionado try-catch para chamar Initialize() no startup

## Como Executar

### Opção 1: Docker Compose (Recomendado)

```bash
# No diretório raiz do projeto
docker-compose up --build
```

A primeira execução levará alguns minutos para:
1. Compilar as imagens Docker
2. Iniciar os containers
3. SQL Server estar pronto (verificação de health)
4. RabbitMQ estar pronto
5. Kafka estar pronto
6. Criar bases de dados automaticamente
7. Criar tabelas e stored procedures

**Endereços úteis após execução:**
- **Betting API**: http://localhost:5000
- **Results API**: http://localhost:5001
- **Analytics API**: http://localhost:5002
- **Grafana**: http://localhost:3000 (admin/admin)
- **Prometheus**: http://localhost:9090
- **RabbitMQ Management**: http://localhost:15672 (guest/guest)

### Opção 2: Execução Local (Development)

Se preferires executar localmente sem Docker:

```bash
# Terminal 1: SQL Server (precisa estar instalado)
# Windows: SQL Server Management Studio ou usar uma instância local

# Terminal 2: Kafka + Zookeeper
# Precisa de ter Docker rodando para a infraestrutura
docker-compose up sqlserver rabbitmq kafka zookeeper prometheus grafana

# Terminal 3: Results API
cd BetStrike.Results.API
dotnet run

# Terminal 4: Betting API
cd BetStrike.Betting.API
dotnet run

# Terminal 5: AsyncWorker
cd BetStrike.AsyncWorker
dotnet run

# Terminal 6: Analytics API
cd BetStrike.Analytics
dotnet run

# Terminal 7: Simulator (opcional, para testar com dados)
cd BetStrike.Simulator
dotnet run
```

## Verificação de Conectividade

Após executar `docker-compose up --build`, verifica:

```bash
# 1. Verifica status dos containers
docker-compose ps

# 2. Verifica logs de uma API (ex: Betting API)
docker-compose logs -f betting-api

# 3. Verifica BD criadas no SQL Server
# (via SQL Management Studio ou Azure Data Studio)
# - Base: "Apostas" (Betting API)
# - Base: "Resultados" (Results API)
# - Base: "Analytics" (Analytics API)

# 4. Testa um endpoint
curl http://localhost:5000/api/Games

# Se obteres um erro, verifica os logs
```

## Troubleshooting

### "Cannot open database Resultados"
- Verifica se o container SQL Server está a rodar: `docker-compose ps`
- Verifica logs: `docker-compose logs sqlserver`
- Aguarda 30-60 segundos para SQL Server estar completamente pronto

### RabbitMQ não conecta
- Verifica: `docker-compose logs rabbitmq`
- Aguarda mensagem "RabbitMQ started"

### Kafka não conecta
- Verifica: `docker-compose logs kafka`
- Aguarda Kafka estar a responder ao health check

### Ports em uso
Se as ports padrão estão em uso, edita `docker-compose.yml`:
```yaml
betting-api:
  ports:
    - "5000:8080"  # muda o primeiro número (ex: 5010:8080)
```

## Estrutura de Dados

### Apostas (Betting API)
- Utilizadores
- Jogos
- Apostas
- Transações
- Resultados

### Resultados (Results API)
- Jogos (federados)
- Eventos_Jogo

### Analytics (Analytics API)
- AnalyticsGames (métricas por jogo)
- MetricsWindow (histórico de métricas)
- Alerts (alertas de anomalias)

## Stack Tecnológico

- **.NET 8** - APIs
- **SQL Server 2022** - Database
- **Apache Kafka** - Event Streaming
- **RabbitMQ** - Message Queue
- **Prometheus** - Metrics
- **Grafana** - Dashboards
- **Docker Compose** - Orquestração

## Próximos Passos

1. Criar dashboard Grafana para visualizar métricas em tempo real
2. Implementar alertas automáticos para exposição financeira
3. Testar com o Simulator para gerar carga
4. Configurar reprocessamento de eventos do Kafka
5. Implementar circuit breaker entre APIs
