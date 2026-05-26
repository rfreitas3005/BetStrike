using Microsoft.Data.SqlClient;

namespace BetStrike.Results.API.Services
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
            var targetDb = string.IsNullOrWhiteSpace(builder.InitialCatalog) ? "Resultados" : builder.InitialCatalog;

            EnsureDatabaseExistsWithRetry(builder, targetDb);

            builder.InitialCatalog = targetDb;
            using var conn = OpenWithRetry(builder.ConnectionString, 90);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
IF OBJECT_ID('dbo.Jogos', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Jogos
    (
        Codigo_Jogo NVARCHAR(50) NOT NULL PRIMARY KEY,
        Data_Jogo DATE NOT NULL,
        Hora_Inicio TIME(0) NOT NULL,
        Equipa_Casa NVARCHAR(100) NOT NULL,
        Equipa_Fora NVARCHAR(100) NOT NULL,
        Tipo_Competicao NVARCHAR(100) NOT NULL,
        Estado_Jogo INT NOT NULL CONSTRAINT DF_Jogos_Estado DEFAULT (1),
        Golos_Casa INT NULL,
        Golos_Fora INT NULL
    );
END

IF COL_LENGTH('dbo.Jogos', 'Estado_Jogo') IS NULL
    ALTER TABLE dbo.Jogos ADD Estado_Jogo INT NOT NULL CONSTRAINT DF_Jogos_Estado DEFAULT (1);

IF COL_LENGTH('dbo.Jogos', 'Golos_Casa') IS NULL
    ALTER TABLE dbo.Jogos ADD Golos_Casa INT NULL;

IF COL_LENGTH('dbo.Jogos', 'Golos_Fora') IS NULL
    ALTER TABLE dbo.Jogos ADD Golos_Fora INT NULL;

IF OBJECT_ID('dbo.Eventos_Jogo', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Eventos_Jogo
    (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Codigo_Jogo NVARCHAR(50) NOT NULL,
        Minuto INT NOT NULL,
        Tipo_Evento NVARCHAR(50) NOT NULL,
        Equipa NVARCHAR(100),
        Jogador NVARCHAR(100),
        Descricao NVARCHAR(500),
        Data_Evento DATETIME2 DEFAULT GETDATE(),
        FOREIGN KEY (Codigo_Jogo) REFERENCES dbo.Jogos(Codigo_Jogo)
    );
END

EXEC('CREATE OR ALTER PROCEDURE dbo.sp_InserirEventoJogo
    @Codigo_Jogo NVARCHAR(50),
    @Minuto INT,
    @Tipo_Evento NVARCHAR(50),
    @Equipa NVARCHAR(100),
    @Jogador NVARCHAR(100),
    @Descricao NVARCHAR(500)
AS
BEGIN
    SET NOCOUNT ON;

    IF NOT EXISTS (SELECT 1 FROM dbo.Jogos WHERE Codigo_Jogo = @Codigo_Jogo)
    BEGIN
        RAISERROR(''Jogo nao encontrado.'', 16, 1);
        RETURN;
    END

    INSERT INTO dbo.Eventos_Jogo
    (
        Codigo_Jogo,
        Minuto,
        Tipo_Evento,
        Equipa,
        Jogador,
        Descricao
    )
    VALUES
    (
        @Codigo_Jogo,
        @Minuto,
        @Tipo_Evento,
        @Equipa,
        @Jogador,
        @Descricao
    );
END');

EXEC('CREATE OR ALTER PROCEDURE dbo.sp_ListarEventosJogo
    @Codigo_Jogo NVARCHAR(50)
AS
BEGIN
    SET NOCOUNT ON;

    SELECT
        Id,
        Codigo_Jogo,
        Minuto,
        Tipo_Evento,
        Equipa,
        Jogador,
        Descricao,
        Data_Evento
    FROM dbo.Eventos_Jogo
    WHERE Codigo_Jogo = @Codigo_Jogo
    ORDER BY Minuto, Data_Evento;
END');

EXEC('CREATE OR ALTER PROCEDURE dbo.sp_EliminarJogo
    @Codigo_Jogo NVARCHAR(50)
AS
BEGIN
    SET NOCOUNT ON;

    DELETE FROM dbo.Eventos_Jogo WHERE Codigo_Jogo = @Codigo_Jogo;
    DELETE FROM dbo.Jogos WHERE Codigo_Jogo = @Codigo_Jogo;
END');

EXEC('CREATE OR ALTER PROCEDURE dbo.sp_InserirJogo
    @Codigo_Jogo NVARCHAR(50),
    @Data_Jogo DATE,
    @Hora_Inicio TIME,
    @Equipa_Casa NVARCHAR(100),
    @Equipa_Fora NVARCHAR(100),
    @Tipo_Competicao NVARCHAR(100)
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (SELECT 1 FROM dbo.Jogos WHERE Codigo_Jogo = @Codigo_Jogo)
    BEGIN
        RAISERROR(''Codigo_Jogo ja existe.'', 16, 1);
        RETURN;
    END

    INSERT INTO dbo.Jogos
    (
        Codigo_Jogo,
        Data_Jogo,
        Hora_Inicio,
        Equipa_Casa,
        Equipa_Fora,
        Tipo_Competicao,
        Estado_Jogo,
        Golos_Casa,
        Golos_Fora
    )
    VALUES
    (
        @Codigo_Jogo,
        @Data_Jogo,
        @Hora_Inicio,
        @Equipa_Casa,
        @Equipa_Fora,
        @Tipo_Competicao,
        1,
        NULL,
        NULL
    );
END');

EXEC('CREATE OR ALTER PROCEDURE dbo.sp_AtualizarJogo
    @Codigo_Jogo NVARCHAR(50),
    @Novo_Estado INT,
    @Golos_Casa INT = NULL,
    @Golos_Fora INT = NULL
AS
BEGIN
    SET NOCOUNT ON;

    IF NOT EXISTS (SELECT 1 FROM dbo.Jogos WHERE Codigo_Jogo = @Codigo_Jogo)
    BEGIN
        RAISERROR(''Jogo nao encontrado.'', 16, 1);
        RETURN;
    END

    DECLARE @Estado_Atual INT = (SELECT Estado_Jogo FROM dbo.Jogos WHERE Codigo_Jogo = @Codigo_Jogo);
    IF @Novo_Estado = 2 AND @Estado_Atual <> 2
    BEGIN
        DELETE FROM dbo.Eventos_Jogo WHERE Codigo_Jogo = @Codigo_Jogo;
    END

    UPDATE dbo.Jogos
       SET Estado_Jogo = @Novo_Estado,
           Golos_Casa = @Golos_Casa,
           Golos_Fora = @Golos_Fora
     WHERE Codigo_Jogo = @Codigo_Jogo;
END');

EXEC('CREATE OR ALTER PROCEDURE dbo.sp_ListarJogos
    @Data_Jogo DATE = NULL,
    @Estado_Jogo INT = NULL
AS
BEGIN
    SET NOCOUNT ON;

    SELECT
        Codigo_Jogo,
        Data_Jogo,
        Hora_Inicio,
        Equipa_Casa,
        Equipa_Fora,
        Tipo_Competicao,
        Estado_Jogo,
        Golos_Casa,
        Golos_Fora
    FROM dbo.Jogos
    WHERE (@Data_Jogo IS NULL OR Data_Jogo = @Data_Jogo)
      AND (@Estado_Jogo IS NULL OR Estado_Jogo = @Estado_Jogo)
    ORDER BY Data_Jogo, Hora_Inicio, Codigo_Jogo;
END');

EXEC('CREATE OR ALTER PROCEDURE dbo.sp_ObterJogo
    @Codigo_Jogo NVARCHAR(50)
AS
BEGIN
    SET NOCOUNT ON;

    SELECT TOP (1)
        Codigo_Jogo,
        Data_Jogo,
        Hora_Inicio,
        Equipa_Casa,
        Equipa_Fora,
        Tipo_Competicao,
        Estado_Jogo,
        Golos_Casa,
        Golos_Fora
    FROM dbo.Jogos
    WHERE Codigo_Jogo = @Codigo_Jogo;
END');

EXEC('CREATE OR ALTER PROCEDURE dbo.sp_EliminarJogo
    @Codigo_Jogo NVARCHAR(50)
AS
BEGIN
    SET NOCOUNT ON;

    DELETE FROM dbo.Jogos WHERE Codigo_Jogo = @Codigo_Jogo;
END');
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
