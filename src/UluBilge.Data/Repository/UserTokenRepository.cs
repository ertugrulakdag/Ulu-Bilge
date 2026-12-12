using Dapper;
using UluBilge.Core.Entities;
using UluBilge.Data.Abstract;

namespace UluBilge.Data.Repository
{
    public sealed class UserTokenRepository(IUnitOfWork unitOfWork) : IUserTokenRepository
    {
        public async Task<UserToken?> GetByTokenHashForUpdateAsync(byte[] tokenHash, CancellationToken ct = default)
        {
            // Kullanici kilidi once alinir ve transaction bitene kadar tutulur.
            // Ayni ailedeki farkli tokenlarla gelen yenileme/iptal istekleri de siralanir.
            var transaction = unitOfWork.Transaction
                ?? throw new InvalidOperationException("Refresh token kilidi etkin bir veritabanı transaction işlemi gerektirir.");
            const string lockUserSql = @"
                SELECT Id FROM public.Users
                WHERE Id = (SELECT UserId FROM public.UserTokens WHERE TokenHash = @TokenHash)
                FOR UPDATE;";
            await unitOfWork.Connection.ExecuteAsync(new CommandDefinition(
                lockUserSql, new { TokenHash = tokenHash }, transaction, cancellationToken: ct));

            // Ayrı komut, kullanıcı kilidini beklerken tamamlanan yenilemelerin son durumunu okur.
            const string sql = @"
                SELECT Id, UserId, TokenHash, FamilyId, SecurityStamp, OAuthClientId, OAuthResource, OAuthScope,
                       CreatedAtUtc, ExpiresAtUtc,
                       ConsumedAtUtc, RevokedAtUtc, ReplacedByTokenId
                FROM public.UserTokens
                WHERE TokenHash = @TokenHash FOR UPDATE;";

            return await unitOfWork.Connection.QuerySingleOrDefaultAsync<UserToken>(new CommandDefinition(
                sql, new { TokenHash = tokenHash }, transaction, cancellationToken: ct));
        }

        public Task<long> InsertAsync(UserToken token, CancellationToken ct = default)
        {
            const string sql = @"
                INSERT INTO public.UserTokens
                    (UserId, TokenHash, FamilyId, SecurityStamp, OAuthClientId, OAuthResource, OAuthScope, CreatedAtUtc, ExpiresAtUtc)
                VALUES
                    (@UserId, @TokenHash, @FamilyId, @SecurityStamp, @OAuthClientId, @OAuthResource, @OAuthScope, @CreatedAtUtc, @ExpiresAtUtc)
                RETURNING Id;";

            return unitOfWork.Connection.QuerySingleAsync<long>(new CommandDefinition(sql, token, unitOfWork.Transaction, cancellationToken: ct));
        }

        public async Task ConsumeAsync(long tokenId, long? replacedByTokenId, DateTime now, CancellationToken ct = default)
        {
            const string sql = @"
                UPDATE public.UserTokens
                SET ConsumedAtUtc = @Now, ReplacedByTokenId = @ReplacedByTokenId
                WHERE Id = @TokenId AND ConsumedAtUtc IS NULL AND RevokedAtUtc IS NULL AND ExpiresAtUtc > @Now;";

            var affected = await unitOfWork.Connection.ExecuteAsync(new CommandDefinition(sql,
                new { TokenId = tokenId, ReplacedByTokenId = replacedByTokenId, Now = now }, unitOfWork.Transaction, cancellationToken: ct));
            if (affected != 1)
                throw new InvalidOperationException("Refresh token tuketilemedi.");
        }

        public async Task RevokeFamilyAsync(Guid familyId, DateTime now, CancellationToken ct = default)
        {
            const string sql = @"
                UPDATE public.UserTokens
                SET RevokedAtUtc = @Now
                WHERE FamilyId = @FamilyId AND RevokedAtUtc IS NULL;";

            await unitOfWork.Connection.ExecuteAsync(new CommandDefinition(sql,
                new { FamilyId = familyId, Now = now }, unitOfWork.Transaction, cancellationToken: ct));
        }
    }
}
