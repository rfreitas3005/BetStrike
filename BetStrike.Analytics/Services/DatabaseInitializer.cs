using Microsoft.Data.SqlClient;

namespace BetStrike.Analytics.Services
{
    public sealed class DatabaseInitializer
    {
        private readonly IConfiguration _configuration;

        public DatabaseInitializer(IConfiguration configuration)
        {
            _configuration = configuration;
        }

        public void Initialize()
        {
            var connectionString = _configuration.GetConnectionString("DefaultConnection");
            if (string.IsNullOrWhiteSpace(connectionString))
                return;

            var builder = new SqlConnectionStringBuilder(connectionString);
            var targetDb = string.IsNullOrWhiteSpace(builder.InitialCatalog) ? "Analytics" : builder.InitialCatalog;

            EnsureDatabaseExistsWithRetry(builder, targetDb);

            builder.InitialCatalog = targetDb;
            using var conn = OpenWithRetry(builder.ConnectionString, 90);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
IF OBJECT_ID('dbo.AnalyticsGames', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.AnalyticsGames
    (
        Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        Codigo_Jogo NVARCHAR(50) NOT NULL UNIQUE,
        TotalApostas INT NOT NULL DEFAULT (0),
        VolumeApostado DECIMAL(18,2) NOT NULL DEFAULT (0),
        ApostasGanhas INT NOT NULL DEFAULT (0),
        ApostasPerdidas INT NOT NULL DEFAULT (0),
        ApostasCasa INT NOT NULL DEFAULT (0),
        ApostasEmpate INT NOT NULL DEFAULT (0),
        ApostasFora INT NOT NULL DEFAULT (0),
        ExposicaoFinanceira DECIMAL(18,2) NOT NULL DEFAULT (0),
        Data_Registro DATETIME2 NOT NULL CONSTRAINT DF_Analytics_Criado DEFAULT SYSUTCDATETIME(),
        Data_Atualizacao DATETIME2 NOT NULL CONSTRAINT DF_Analytics_Atualizado DEFAULT SYSUTCDATETIME()
    );
END
ELSE
BEGIN
    -- Adicionar colunas novas caso a tabela já exista de versão anterior
    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.AnalyticsGames') AND name = 'ApostasCasa')
        ALTER TABLE dbo.AnalyticsGames ADD ApostasCasa INT NOT NULL DEFAULT (0);
    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.AnalyticsGames') AND name = 'ApostasEmpate')
        ALTER TABLE dbo.AnalyticsGames ADD ApostasEmpate INT NOT NULL DEFAULT (0);
    IF NOT EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.AnalyticsGames') AND name = 'ApostasFora')
        ALTER TABLE dbo.AnalyticsGames ADD ApostasFora INT NOT NULL DEFAULT (0);
END

IF OBJECT_ID('dbo.MetricsWindow', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.MetricsWindow
    (
        Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        Timestamp DATETIME2 NOT NULL,
        BetsCount INT NOT NULL,
        TotalVolume DECIMAL(18,2) NOT NULL,
        WinCount INT NOT NULL,
        LossCount INT NOT NULL,
        DrawCount INT NOT NULL
    );
    CREATE INDEX IDX_MetricsWindow_Timestamp ON dbo.MetricsWindow(Timestamp);
END

IF OBJECT_ID('dbo.Alerts', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Alerts
    (
        Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        AlertType NVARCHAR(100) NOT NULL,
        Severity INT NOT NULL,
        Message NVARCHAR(MAX) NOT NULL,
        Acknowledged BIT NOT NULL DEFAULT (0),
        Created_At DATETIME2 NOT NULL CONSTRAINT DF_Alerts_Created DEFAULT SYSUTCDATETIME(),
        Resolved_At DATETIME2 NULL
    );
    CREATE INDEX IDX_Alerts_AlertType ON dbo.Alerts(AlertType);
    CREATE INDEX IDX_Alerts_Severity ON dbo.Alerts(Severity);
END
";
            cmd.ExecuteNonQuery();

        }

        private static void EnsureDatabaseExistsWithRetry(SqlConnectionStringBuilder baseBuilder, string dbName)
        {
            var masterBuilder = new SqlConnectionStringBuilder(baseBuilder.ConnectionString)
            {
                InitialCatalog = "master"
            };

            using var conn = OpenWithRetry(masterBuilder.ConnectionString, 90);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $@"
IF DB_ID(N'{EscapeSqlLiteral(dbName)}') IS NULL
BEGIN
    CREATE DATABASE [{dbName.Replace("]", "]]")}];
END
";
            cmd.ExecuteNonQuery();
        }

        private static SqlConnection OpenWithRetry(string connectionString, int timeoutSeconds)
        {
            SqlConnection? conn = null;
            var start = DateTime.UtcNow;
            Exception? lastError = null;

            while ((DateTime.UtcNow - start).TotalSeconds < timeoutSeconds)
            {
                try
                {
                    conn = new SqlConnection(connectionString);
                    conn.Open();
                    return conn;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    try { conn?.Dispose(); } catch { }
                    Thread.Sleep(2000);
                }
            }

            throw new Exception("Nao foi possivel ligar ao SQL Server a tempo.", lastError);
        }

        private static string EscapeSqlLiteral(string value) => value.Replace("'", "''");
    }
}
