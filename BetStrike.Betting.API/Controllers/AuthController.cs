using BetStrike.Betting.API.Models;
using BetStrike.Betting.API.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;

namespace BetStrike.Betting.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class AuthController : ControllerBase
    {
        private readonly IConfiguration _configuration;
        private readonly string _connectionString;

        public AuthController(IConfiguration configuration)
        {
            _configuration = configuration;
            _connectionString = configuration.GetConnectionString("DefaultConnection") ?? "";
        }

        [HttpPost("register")]
        public IActionResult Register([FromBody] RegisterDto dto)
        {
            if (string.IsNullOrWhiteSpace(_connectionString))
                return Problem("Connection string DefaultConnection não configurada.");

            var username = (dto.Username ?? "").Trim();
            if (username.Length < 3) return BadRequest(new { erro = "Username tem de ter pelo menos 3 caracteres." });
            if (string.IsNullOrWhiteSpace(dto.Password) || dto.Password.Length < 6)
                return BadRequest(new { erro = "Password tem de ter pelo menos 6 caracteres." });

            var (hash, salt) = PasswordHasher.Hash(dto.Password);

            using var conn = new SqlConnection(_connectionString);
            using var cmd = new SqlCommand("sp_RegistarUtilizador", conn);
            cmd.CommandType = System.Data.CommandType.StoredProcedure;

            cmd.Parameters.AddWithValue("@Username", username);
            cmd.Parameters.AddWithValue("@PasswordHash", hash);
            cmd.Parameters.AddWithValue("@PasswordSalt", salt);

            var pNovoId = cmd.Parameters.Add("@NovoId", System.Data.SqlDbType.Int);
            pNovoId.Direction = System.Data.ParameterDirection.Output;

            try
            {
                conn.Open();
                cmd.ExecuteNonQuery();

                var id = (int)pNovoId.Value;
                var token = CreateToken(id, username);
                
                return Ok(new { token, user = new { id, username } });
            }
            catch (SqlException ex) when (ex.Number == 50003)
            {
                return BadRequest(new { erro = ex.Message }); // Username já existe
            }
            catch (Exception ex)
            {
                return BadRequest(new { erro = "Erro ao registar: " + ex.Message });
            }
        }

        [HttpPost("login")]
        public IActionResult Login([FromBody] LoginDto dto)
        {
            if (string.IsNullOrWhiteSpace(_connectionString))
                return Problem("Connection string DefaultConnection não configurada.");

            var username = (dto.Username ?? "").Trim();
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(dto.Password))
                return BadRequest(new { erro = "Username e Password são obrigatórios." });

            using var conn = new SqlConnection(_connectionString);
            using var cmd = new SqlCommand("sp_LoginUtilizador", conn);
            cmd.CommandType = System.Data.CommandType.StoredProcedure;
            cmd.Parameters.AddWithValue("@Username", username);

            try
            {
                conn.Open();
                using var reader = cmd.ExecuteReader();
                if (!reader.Read())
                    return Unauthorized(new { erro = "Credenciais inválidas." });

                var id = Convert.ToInt32(reader["Id"]);
                var storedHash = (byte[])reader["PasswordHash"];
                var storedSalt = (byte[])reader["PasswordSalt"];

                if (!PasswordHasher.Verify(dto.Password, storedHash, storedSalt))
                    return Unauthorized(new { erro = "Credenciais inválidas." });

                var token = CreateToken(id, username);
                return Ok(new { token, user = new { id, username } });
            }
            catch (Exception ex)
            {
                return Problem("Erro interno no login: " + ex.Message);
            }
        }

        private string CreateToken(int userId, string username)
        {
            var issuer = _configuration["Jwt:Issuer"] ?? "BetStrike";
            var audience = _configuration["Jwt:Audience"] ?? "BetStrike";
            var key = _configuration["Jwt:Key"] ?? "";

            var signingKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key));
            var creds = new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256);

            var claims = new[]
            {
                new Claim(JwtRegisteredClaimNames.Sub, userId.ToString()),
                new Claim(JwtRegisteredClaimNames.UniqueName, username),
                new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                new Claim(ClaimTypes.Name, username)
            };

            var jwt = new JwtSecurityToken(
                issuer: issuer,
                audience: audience,
                claims: claims,
                expires: DateTime.UtcNow.AddHours(8),
                signingCredentials: creds
            );

            return new JwtSecurityTokenHandler().WriteToken(jwt);
        }
    }
}