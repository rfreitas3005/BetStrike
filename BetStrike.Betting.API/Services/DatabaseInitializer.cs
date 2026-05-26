using Microsoft.Data.SqlClient;

namespace BetStrike.Betting.API.Services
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

            // In docker-compose the API may start before SQL Server is ready.
            // Also, the target DB may not exist yet. We ensure the DB exists via master.
            var builder = new SqlConnectionStringBuilder(connectionString);
            var targetDb = string.IsNullOrWhiteSpace(builder.InitialCatalog) ? "Apostas" : builder.InitialCatalog;

            EnsureDatabaseExistsWithRetry(builder, targetDb);

            builder.InitialCatalog = targetDb;
            using var conn = OpenWithRetry(builder.ConnectionString, 60);

            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
IF OBJECT_ID('dbo.Utilizadores', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Utilizadores
    (
        Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        Username NVARCHAR(60) NOT NULL UNIQUE,
        PasswordHash VARBINARY(32) NOT NULL,
        PasswordSalt VARBINARY(16) NOT NULL,
        Saldo DECIMAL(18,2) NOT NULL CONSTRAINT DF_Utilizadores_Saldo DEFAULT (50.00),
        Criado_Em DATETIME2 NOT NULL CONSTRAINT DF_Utilizadores_CriadoEm DEFAULT SYSUTCDATETIME()
    );
END

IF OBJECT_ID('dbo.Jogos', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Jogos
    (
        Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        Codigo_Jogo NVARCHAR(50) NOT NULL UNIQUE,
        Data_Jogo DATE NOT NULL,
        Hora_Inicio TIME(0) NOT NULL,
        Equipa_Casa NVARCHAR(100) NOT NULL,
        Equipa_Fora NVARCHAR(100) NOT NULL,
        Tipo_Competicao NVARCHAR(100) NOT NULL,
        Estado_Jogo INT NOT NULL CONSTRAINT DF_Jogos_Estado DEFAULT (1)
    );
END

IF OBJECT_ID('dbo.Resultados', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Resultados
    (
        Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        JogoId INT NOT NULL UNIQUE,
        Golos_Casa INT NOT NULL,
        Golos_Fora INT NOT NULL,
        Data_Atualizacao DATETIME2 NOT NULL CONSTRAINT DF_Resultados_Data DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_Resultados_Jogos FOREIGN KEY (JogoId) REFERENCES dbo.Jogos(Id) ON DELETE CASCADE
    );
END

IF OBJECT_ID('dbo.Apostas', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Apostas
    (
        Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        UtilizadorId INT NOT NULL,
        Codigo_Jogo NVARCHAR(50) NOT NULL,
        Tipo_Aposta NVARCHAR(20) NOT NULL,
        Valor DECIMAL(18,2) NOT NULL,
        Odd DECIMAL(18,2) NOT NULL CONSTRAINT DF_Apostas_Odd DEFAULT (1.50),
        Estado INT NOT NULL CONSTRAINT DF_Apostas_Estado DEFAULT (1),
        Criada_Em DATETIME2 NOT NULL CONSTRAINT DF_Apostas_CriadaEm DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_Apostas_Utilizadores FOREIGN KEY (UtilizadorId) REFERENCES dbo.Utilizadores(Id)
    );
END

IF OBJECT_ID('dbo.Transacoes', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.Transacoes
    (
        Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
        UtilizadorId INT NOT NULL,
        Tipo_Transacao NVARCHAR(2) NOT NULL,
        Valor DECIMAL(18,2) NOT NULL,
        Data_Transacao DATETIME2 NOT NULL CONSTRAINT DF_Transacoes_Data DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_Transacoes_Utilizadores FOREIGN KEY (UtilizadorId) REFERENCES dbo.Utilizadores(Id)
    );
END

EXEC('CREATE OR ALTER PROCEDURE dbo.sp_ListarApostas
    @UtilizadorId INT,
    @Codigo_Jogo NVARCHAR(50) = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SELECT Id, Codigo_Jogo, Tipo_Aposta, Valor, Estado, Criada_Em
    FROM dbo.Apostas
    WHERE UtilizadorId = @UtilizadorId
      AND (@Codigo_Jogo IS NULL OR Codigo_Jogo = @Codigo_Jogo)
    ORDER BY Id DESC;
END');

EXEC('CREATE OR ALTER PROCEDURE dbo.sp_InserirAposta
    @UtilizadorId INT,
    @Codigo_Jogo NVARCHAR(50),
    @Tipo_Aposta NVARCHAR(20),
    @Valor DECIMAL(18,2),
    @Odd DECIMAL(18,2) = 1.50,
    @NovoId INT OUTPUT,
    @Estado INT OUTPUT,
    @CriadaEm DATETIME2 OUTPUT
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @SaldoAtual DECIMAL(18,2);

    BEGIN TRY
        BEGIN TRANSACTION;

        SELECT @SaldoAtual = Saldo FROM dbo.Utilizadores WITH (UPDLOCK) WHERE Id = @UtilizadorId;
        IF @SaldoAtual IS NULL THROW 50001, ''Utilizador não encontrado.'', 1;
        IF @Valor > @SaldoAtual THROW 50002, ''Saldo insuficiente.'', 1;

        UPDATE dbo.Utilizadores SET Saldo = Saldo - @Valor WHERE Id = @UtilizadorId;
        INSERT INTO dbo.Transacoes (UtilizadorId, Tipo_Transacao, Valor) VALUES (@UtilizadorId, ''AP'', @Valor);

        DECLARE @T TABLE (Id INT, Estado INT, Criada_Em DATETIME2);
        
        INSERT INTO dbo.Apostas (UtilizadorId, Codigo_Jogo, Tipo_Aposta, Valor, Estado, Odd)
        OUTPUT inserted.Id, inserted.Estado, inserted.Criada_Em INTO @T
        VALUES (@UtilizadorId, @Codigo_Jogo, @Tipo_Aposta, @Valor, 1, @Odd);

        SELECT TOP 1 @NovoId = Id, @Estado = Estado, @CriadaEm = Criada_Em FROM @T;

        COMMIT TRANSACTION;
    END TRY
    BEGIN CATCH
        IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
        THROW;
    END CATCH
END');
EXEC('CREATE OR ALTER TRIGGER dbo.trg_PagamentosApostas
ON dbo.Apostas
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    -- Garante que só disparamos o trigger se o Estado foi realmente alterado
    IF UPDATE(Estado)
    BEGIN
        -- =========================================================================
        -- 1. APOSTAS GANHAS (Estado passou de 1 para 2)
        -- Pagamos o prémio (Valor * Odd)
        -- =========================================================================
        
        -- Inserir Transação do tipo PG (Pagamento de Prémio)
        INSERT INTO dbo.Transacoes (UtilizadorId, Tipo_Transacao, Valor)
        SELECT i.UtilizadorId, ''PG'', (i.Valor * i.Odd)
        FROM inserted i
        INNER JOIN deleted d ON i.Id = d.Id
        WHERE i.Estado = 2 AND d.Estado = 1;

        -- Atualizar Saldo do Utilizador somando o prémio
        UPDATE u
        SET u.Saldo = u.Saldo + (i.Valor * i.Odd)
        FROM dbo.Utilizadores u
        INNER JOIN inserted i ON u.Id = i.UtilizadorId
        INNER JOIN deleted d ON i.Id = d.Id
        WHERE i.Estado = 2 AND d.Estado = 1;

        -- =========================================================================
        -- 2. APOSTAS ANULADAS (Estado passou de 1 para 4)
        -- Devolvemos o valor exato apostado (Reembolso)
        -- =========================================================================

        -- Inserir Transação do tipo RE (Reembolso)
        INSERT INTO dbo.Transacoes (UtilizadorId, Tipo_Transacao, Valor)
        SELECT i.UtilizadorId, ''RE'', i.Valor
        FROM inserted i
        INNER JOIN deleted d ON i.Id = d.Id
        WHERE i.Estado = 4 AND d.Estado = 1;

        -- Atualizar Saldo do Utilizador devolvendo o dinheiro
        UPDATE u
        SET u.Saldo = u.Saldo + i.Valor
        FROM dbo.Utilizadores u
        INNER JOIN inserted i ON u.Id = i.UtilizadorId
        INNER JOIN deleted d ON i.Id = d.Id
        WHERE i.Estado = 4 AND d.Estado = 1;
        
        -- Nota: Apostas Perdidas (Estado 3) não fazem nada porque o dinheiro já 
        -- foi debitado no momento em que a aposta foi criada.
    END
END');

EXEC('CREATE OR ALTER PROCEDURE dbo.sp_ResolverApostasJogo
    @Codigo_Jogo NVARCHAR(50),
    @Novo_Estado INT,
    @Golos_Casa INT = NULL,
    @Golos_Fora INT = NULL
AS
BEGIN
    SET NOCOUNT ON;

    -- Se o Jogo for Cancelado (4) ou Adiado (5), todas as apostas são Anuladas (4)
    IF @Novo_Estado IN (4, 5)
    BEGIN
        UPDATE dbo.Apostas
        SET Estado = 4 -- Estado 4 = Anulada
        WHERE Codigo_Jogo = @Codigo_Jogo AND Estado = 1; -- Apenas apostas pendentes
        RETURN;
    END

    -- Se o Jogo for Finalizado (3), resolvemos as apostas consoante o resultado
    IF @Novo_Estado = 3
    BEGIN
        -- 1. Resolver Apostas na Equipa da CASA
        UPDATE dbo.Apostas
        SET Estado = CASE WHEN @Golos_Casa > @Golos_Fora THEN 2 ELSE 3 END
        WHERE Codigo_Jogo = @Codigo_Jogo AND Estado = 1 AND Tipo_Aposta = ''CASA'';

        -- 2. Resolver Apostas no EMPATE
        UPDATE dbo.Apostas
        SET Estado = CASE WHEN @Golos_Casa = @Golos_Fora THEN 2 ELSE 3 END
        WHERE Codigo_Jogo = @Codigo_Jogo AND Estado = 1 AND Tipo_Aposta = ''EMPATE'';

        -- 3. Resolver Apostas na Equipa de FORA
        UPDATE dbo.Apostas
        SET Estado = CASE WHEN @Golos_Fora > @Golos_Casa THEN 2 ELSE 3 END
        WHERE Codigo_Jogo = @Codigo_Jogo AND Estado = 1 AND Tipo_Aposta = ''FORA'';
    END
END');
EXEC('CREATE OR ALTER PROCEDURE dbo.sp_InserirJogoLocal
    @Codigo_Jogo NVARCHAR(50),
    @Data_Jogo DATE,
    @Hora_Inicio TIME,
    @Equipa_Casa NVARCHAR(100),
    @Equipa_Fora NVARCHAR(100),
    @Tipo_Competicao NVARCHAR(100)
AS
BEGIN
    SET NOCOUNT ON;
    
    -- Só insere se não existir para evitar duplicados
    IF NOT EXISTS (SELECT 1 FROM dbo.Jogos WHERE Codigo_Jogo = @Codigo_Jogo)
    BEGIN
        INSERT INTO dbo.Jogos (Codigo_Jogo, Data_Jogo, Hora_Inicio, Equipa_Casa, Equipa_Fora, Tipo_Competicao, Estado_Jogo)
        VALUES (@Codigo_Jogo, @Data_Jogo, @Hora_Inicio, @Equipa_Casa, @Equipa_Fora, @Tipo_Competicao, 1);
    END
END');

EXEC('CREATE OR ALTER PROCEDURE dbo.sp_AtualizarJogoLocal
    @Codigo_Jogo NVARCHAR(50),
    @Novo_Estado INT,
    @Golos_Casa INT = NULL,
    @Golos_Fora INT = NULL
AS
BEGIN
    SET NOCOUNT ON;
    
    -- Atualiza o estado do jogo na tabela local
    UPDATE dbo.Jogos 
    SET Estado_Jogo = @Novo_Estado 
    WHERE Codigo_Jogo = @Codigo_Jogo;

    -- Se o jogo terminou (3) com golos, insere o resultado na tabela dbo.Resultados
    IF @Novo_Estado = 3 AND @Golos_Casa IS NOT NULL AND @Golos_Fora IS NOT NULL
    BEGIN
        DECLARE @JogoId INT;
        SELECT @JogoId = Id FROM dbo.Jogos WHERE Codigo_Jogo = @Codigo_Jogo;

        IF @JogoId IS NOT NULL AND NOT EXISTS (SELECT 1 FROM dbo.Resultados WHERE JogoId = @JogoId)
        BEGIN
            INSERT INTO dbo.Resultados (JogoId, Golos_Casa, Golos_Fora) 
            VALUES (@JogoId, @Golos_Casa, @Golos_Fora);
        END
    END
END');
EXEC('CREATE OR ALTER PROCEDURE dbo.sp_RegistarUtilizador
    @Username NVARCHAR(60),
    @PasswordHash VARBINARY(32),
    @PasswordSalt VARBINARY(16),
    @NovoId INT OUTPUT
AS
BEGIN
    SET NOCOUNT ON;
    
    IF EXISTS (SELECT 1 FROM dbo.Utilizadores WHERE Username = @Username)
    BEGIN
        THROW 50003, ''Username já existe.'', 1;
    END

    -- O Saldo vai assumir automaticamente o DEFAULT de 50.00 que definimos na tabela
    INSERT INTO dbo.Utilizadores (Username, PasswordHash, PasswordSalt)
    VALUES (@Username, @PasswordHash, @PasswordSalt);

    SET @NovoId = SCOPE_IDENTITY();
END');

EXEC('CREATE OR ALTER PROCEDURE dbo.sp_LoginUtilizador
    @Username NVARCHAR(60)
AS
BEGIN
    SET NOCOUNT ON;
    
    SELECT TOP 1 Id, Username, PasswordHash, PasswordSalt
    FROM dbo.Utilizadores
    WHERE Username = @Username;
END');
EXEC('CREATE OR ALTER PROCEDURE dbo.sp_CancelarAposta
    @Id INT,
    @UtilizadorId INT
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @Codigo_Jogo NVARCHAR(50);
    DECLARE @EstadoAposta INT;
    DECLARE @EstadoJogo INT;

    -- 1. Verifica se a aposta existe e pertence ao utilizador
    SELECT @Codigo_Jogo = Codigo_Jogo, @EstadoAposta = Estado
    FROM dbo.Apostas
    WHERE Id = @Id AND UtilizadorId = @UtilizadorId;

    IF @Codigo_Jogo IS NULL THROW 50004, ''Aposta não encontrada.'', 1;
    IF @EstadoAposta <> 1 THROW 50005, ''Apenas apostas pendentes podem ser canceladas.'', 1;

    -- 2. Verifica se o jogo ainda está Agendado (Estado 1)
    SELECT @EstadoJogo = Estado_Jogo
    FROM dbo.Jogos
    WHERE Codigo_Jogo = @Codigo_Jogo;

    IF @EstadoJogo <> 1 THROW 50006, ''Só é possível cancelar apostas de jogos não iniciados (Agendados).'', 1;

    -- 3. Anula a aposta (Estado 4)
    -- MAGIA: O teu Trigger trg_PagamentosApostas vai apanhar esta mudança para 4 
    -- e devolver automaticamente o valor ao Saldo do utilizador!
    UPDATE dbo.Apostas
    SET Estado = 4
    WHERE Id = @Id;
END');

EXEC('CREATE OR ALTER PROCEDURE dbo.sp_EstatisticasJogo
    @Codigo_Jogo NVARCHAR(50)
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @TotalApostado DECIMAL(18,2) = 0;
    DECLARE @TotalPago DECIMAL(18,2) = 0;

    SELECT @TotalApostado = ISNULL(SUM(Valor), 0) FROM dbo.Apostas WHERE Codigo_Jogo = @Codigo_Jogo;
    SELECT @TotalPago = ISNULL(SUM(Valor * Odd), 0) FROM dbo.Apostas WHERE Codigo_Jogo = @Codigo_Jogo AND Estado = 2;

    SELECT 
        @TotalApostado AS TotalApostado,
        (@TotalApostado - @TotalPago) AS MargemPlataforma,
        (SELECT COUNT(*) FROM dbo.Apostas WHERE Codigo_Jogo = @Codigo_Jogo AND Tipo_Aposta = ''CASA'') AS ApostasCasa,
        (SELECT COUNT(*) FROM dbo.Apostas WHERE Codigo_Jogo = @Codigo_Jogo AND Tipo_Aposta = ''EMPATE'') AS ApostasEmpate,
        (SELECT COUNT(*) FROM dbo.Apostas WHERE Codigo_Jogo = @Codigo_Jogo AND Tipo_Aposta = ''FORA'') AS ApostasFora,
        (SELECT COUNT(*) FROM dbo.Apostas WHERE Codigo_Jogo = @Codigo_Jogo AND Estado = 1) AS Pendentes,
        (SELECT COUNT(*) FROM dbo.Apostas WHERE Codigo_Jogo = @Codigo_Jogo AND Estado = 2) AS Ganhas,
        (SELECT COUNT(*) FROM dbo.Apostas WHERE Codigo_Jogo = @Codigo_Jogo AND Estado = 3) AS Perdidas,
        (SELECT COUNT(*) FROM dbo.Apostas WHERE Codigo_Jogo = @Codigo_Jogo AND Estado = 4) AS Anuladas;
END');

EXEC('CREATE OR ALTER PROCEDURE dbo.sp_EstatisticasCompeticao
    @Tipo_Competicao NVARCHAR(100)
AS
BEGIN
    SET NOCOUNT ON;

    DECLARE @TotalJogos INT = 0;
    DECLARE @TotalGolos INT = 0;
    DECLARE @VolumeApostado DECIMAL(18,2) = 0;

    SELECT @TotalJogos = COUNT(*) FROM dbo.Jogos WHERE Tipo_Competicao = @Tipo_Competicao AND Estado_Jogo = 3;
    
    SELECT @TotalGolos = ISNULL(SUM(r.Golos_Casa + r.Golos_Fora), 0)
    FROM dbo.Jogos j
    INNER JOIN dbo.Resultados r ON j.Id = r.JogoId
    WHERE j.Tipo_Competicao = @Tipo_Competicao;

    SELECT @VolumeApostado = ISNULL(SUM(a.Valor), 0)
    FROM dbo.Apostas a
    INNER JOIN dbo.Jogos j ON a.Codigo_Jogo = j.Codigo_Jogo
    WHERE j.Tipo_Competicao = @Tipo_Competicao;

    DECLARE @MediaGolos DECIMAL(5,2) = 0;
    IF @TotalJogos > 0 SET @MediaGolos = CAST(@TotalGolos AS DECIMAL(5,2)) / @TotalJogos;

    DECLARE @VitoriasCasa INT = (SELECT COUNT(*) FROM dbo.Jogos j INNER JOIN dbo.Resultados r ON j.Id = r.JogoId WHERE j.Tipo_Competicao = @Tipo_Competicao AND r.Golos_Casa > r.Golos_Fora);
    DECLARE @Empates INT = (SELECT COUNT(*) FROM dbo.Jogos j INNER JOIN dbo.Resultados r ON j.Id = r.JogoId WHERE j.Tipo_Competicao = @Tipo_Competicao AND r.Golos_Casa = r.Golos_Fora);
    DECLARE @VitoriasFora INT = (SELECT COUNT(*) FROM dbo.Jogos j INNER JOIN dbo.Resultados r ON j.Id = r.JogoId WHERE j.Tipo_Competicao = @Tipo_Competicao AND r.Golos_Casa < r.Golos_Fora);

    DECLARE @TaxaCasa DECIMAL(5,2) = 0, @TaxaEmpate DECIMAL(5,2) = 0, @TaxaFora DECIMAL(5,2) = 0;
    IF @TotalJogos > 0
    BEGIN
        SET @TaxaCasa = (CAST(@VitoriasCasa AS DECIMAL(5,2)) / @TotalJogos) * 100;
        SET @TaxaEmpate = (CAST(@Empates AS DECIMAL(5,2)) / @TotalJogos) * 100;
        SET @TaxaFora = (CAST(@VitoriasFora AS DECIMAL(5,2)) / @TotalJogos) * 100;
    END

    SELECT 
        @MediaGolos AS MediaGolosPorJogo,
        @VolumeApostado AS VolumeTotalApostado,
        @TaxaCasa AS TaxaVitoriaCasa,
        @TaxaEmpate AS TaxaEmpate,
        @TaxaFora AS TaxaVitoriaFora;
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
            var lastError = (Exception?)null;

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
                    try { conn?.Dispose(); } catch { /* ignore */ }
                    Thread.Sleep(2000);
                }
            }

            throw new Exception("Não foi possível ligar ao SQL Server a tempo.", lastError);
        }

        private static string EscapeSqlLiteral(string value) => value.Replace("'", "''");
    }
}