using Dapper;
using UluBilge.Core.Entities;
using UluBilge.Data.Abstract;

namespace UluBilge.Data.Repository
{
    public sealed class OAuthClientRepository(IUnitOfWork unitOfWork) : IOAuthClientRepository
    {
        public async Task<OAuthClient?> GetByClientIdAsync(string clientId, CancellationToken ct = default)
        {
            const string sql = @"
                SELECT ClientId, DisplayName, IsActive, CreatedAtUtc
                FROM public.OAuthClients
                WHERE ClientId = @ClientId;

                SELECT RedirectUri
                FROM public.OAuthClientRedirectUris
                WHERE ClientId = @ClientId;";

            using var results = await unitOfWork.Connection.QueryMultipleAsync(new CommandDefinition(sql, new { ClientId = clientId }, unitOfWork.Transaction, cancellationToken: ct));
            var client = await results.ReadSingleOrDefaultAsync<OAuthClient>();
            var redirectUris = await results.ReadAsync<string>();

            // OAuth istemci kimliği kayıtlı değerle birebir aynı olmalıdır.
            if (client is null || !string.Equals(client.ClientId, clientId, StringComparison.Ordinal))
            {
                return null;
            }

            client.RedirectUris = redirectUris.ToArray();
            return client;
        }

        public async Task<bool> TryInsertAsync(OAuthClient client, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(client);
            if (unitOfWork.Transaction is null)
            {
                throw new InvalidOperationException("OAuth istemci kaydı etkin bir veritabanı transaction işlemi gerektirir.");
            }

            // Kayıt sınırını API instance'ları arasında uygular. Kilit, dönüş adresleri
            // dahil tüm transaction bitene kadar tutulur; sonraki komut güncel sayıyı okur.
            await unitOfWork.Connection.ExecuteAsync(new CommandDefinition(
                "LOCK TABLE public.OAuthClients IN EXCLUSIVE MODE;", transaction: unitOfWork.Transaction, cancellationToken: ct));

            const string insertClientSql = @"
                INSERT INTO public.OAuthClients (ClientId, DisplayName, IsActive, CreatedAtUtc)
                SELECT @ClientId, @DisplayName, @IsActive, @CreatedAtUtc
                WHERE (SELECT COUNT(*) FROM public.OAuthClients WHERE IsActive) < 1000
                    AND NOT EXISTS (SELECT 1 FROM public.OAuthClients WHERE ClientId = @ClientId)
                RETURNING TRUE;";

            var inserted = await unitOfWork.Connection.QuerySingleOrDefaultAsync<bool>(new CommandDefinition(insertClientSql, client, unitOfWork.Transaction, cancellationToken: ct));
            if (!inserted)
            {
                return false;
            }

            const string insertRedirectUriSql = @"
                INSERT INTO public.OAuthClientRedirectUris (ClientId, RedirectUri)
                VALUES (@ClientId, @RedirectUri);";

            var redirectUris = client.RedirectUris.Distinct(StringComparer.Ordinal).Select(redirectUri => new { client.ClientId, RedirectUri = redirectUri });
            await unitOfWork.Connection.ExecuteAsync(new CommandDefinition(insertRedirectUriSql, redirectUris, unitOfWork.Transaction, cancellationToken: ct));
            return true;
        }
    }
}
