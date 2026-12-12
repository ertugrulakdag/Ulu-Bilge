using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using UluBilge.Core.Exceptions;

namespace UluBilge.Api.Exceptions
{
    public sealed class ApiExceptionHandler(IProblemDetailsService problemDetailsService, ILogger<ApiExceptionHandler> logger) : IExceptionHandler
    {
        public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
        {
            var (status, title, detail) = exception switch
            {
                ValidationException validation => (StatusCodes.Status400BadRequest, "Geçersiz istek", validation.Message),
                NotFoundException notFound => (StatusCodes.Status404NotFound, "Kayıt bulunamadı", notFound.Message),
                UnauthorizedException unauthorized => (StatusCodes.Status401Unauthorized, "Yetkisiz erişim veya kimlik doğrulama başarısız", unauthorized.Message),
                CustomException customEx => (StatusCodes.Status422UnprocessableEntity, "İşlem gerçekleştirilemedi", customEx.Message),
                CommitException commitEx => (466, "İşlem reddedildi, veri kaydedildi.", commitEx.Message),
                PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } => (StatusCodes.Status409Conflict, "Kayıt zaten var", "Bu bölge numarasıyla bir kayıt zaten bulunuyor."),
                PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation } => (StatusCodes.Status409Conflict, "İlişkili kayıt var", "Bölge kaydı, ilişkili Territories kayıtları nedeniyle silinemiyor."),
                _ => (StatusCodes.Status500InternalServerError, "İşlem tamamlanamadı", "Beklenmeyen bir hata oluştu.")
            };

            if (status == StatusCodes.Status500InternalServerError)
            {
                logger.LogError(exception, "İstek işlenirken hata oluştu. İzleme numarası: {TraceId}", httpContext.TraceIdentifier);
            }

            httpContext.Response.StatusCode = status;
            return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
            {
                HttpContext = httpContext,
                Exception = exception,
                ProblemDetails = new ProblemDetails
                {
                    Status = status,
                    Title = title,
                    Detail = detail,
                    Extensions = { ["traceId"] = httpContext.TraceIdentifier }
                }
            });
        }
    }
}
