using Anamnys.Server.AccessLogs;
using Anamnys.Server.Auth;
using Anamnys.Server.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;

namespace Anamnys.Server.Profile;

public static class ProfileEndpoints
{
    // The realm is in the path rather than inferred from "whichever cookie
    // authenticated": one browser can hold a provider and a patient session at once
    // (distinct cookie names, all at Path=/, all sent to /api), and guessing could edit
    // the wrong person's profile. Each handler authenticates its own realm's cookie.
    public static void MapProfileEndpoints(this RouteGroupBuilder phi)
    {
        phi.MapGet("providers/me/profile", async (HttpContext httpContext, AnamnysDbContext db, CancellationToken cancellationToken) =>
        {
            if (await LocalIdForAsync(httpContext, AuthSchemes.ProviderCookie) is not { } localId)
            {
                return Results.Unauthorized();
            }

            var provider = await db.Providers.SingleOrDefaultAsync(p => p.Id == localId, cancellationToken);
            return provider is null
                ? Results.NotFound()
                : Results.Ok(new ProviderProfileResponse(provider.Email, provider.Name, provider.CouncilType, provider.CouncilNumber, provider.CouncilState, provider.CboCode, provider.PracticeCity, provider.CouncilUf));
        }).NoReadLog("own_profile");

        phi.MapPut("providers/me/profile", async (
            UpdateProviderProfileRequest request,
            HttpContext httpContext,
            AnamnysDbContext db,
            CancellationToken cancellationToken) =>
        {
            if (await LocalIdForAsync(httpContext, AuthSchemes.ProviderCookie) is not { } localId)
            {
                return Results.Unauthorized();
            }

            var errors = request.Validate();
            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            var provider = await db.Providers.SingleOrDefaultAsync(p => p.Id == localId, cancellationToken);
            if (provider is null)
            {
                return Results.NotFound();
            }

            provider.Name = ProfileText.Clean(request.Name)!;
            var previousCouncil = provider.CouncilType;
            provider.CouncilType = ProfileText.Clean(request.CouncilType);
            provider.CouncilNumber = ProfileText.Clean(request.CouncilNumber);
            provider.CouncilState = ProfileText.Clean(request.CouncilState);
            // Like the CBO, a request without a UF keeps the stored one (the profile form before Task 6 does not send it); removing
            // the council clears it.
            provider.CouncilUf = provider.CouncilType is null ? null : request.CleanCouncilUf ?? provider.CouncilUf;
            provider.CboCode = ProfessionalCouncil.ResolveCbo(previousCouncil, provider.CouncilType, ProfileText.Clean(request.CboCode), provider.CboCode);
            provider.PracticeCity = ProfileText.Clean(request.PracticeCity);
            provider.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        });

        phi.MapGet("patients/me/profile", async (HttpContext httpContext, AnamnysDbContext db, CancellationToken cancellationToken) =>
        {
            if (await LocalIdForAsync(httpContext, AuthSchemes.PatientCookie) is not { } localId)
            {
                return Results.Unauthorized();
            }

            var account = await db.PatientAccounts.SingleOrDefaultAsync(a => a.Id == localId, cancellationToken);
            return account is null
                ? Results.NotFound()
                : Results.Ok(new PatientProfileResponse(
                    account.Email, account.FirstName, account.LastName, account.Phone, account.DateOfBirth));
        }).NoReadLog("own_profile");

        phi.MapPut("patients/me/profile", async (
            UpdatePatientProfileRequest request,
            HttpContext httpContext,
            AnamnysDbContext db,
            CancellationToken cancellationToken) =>
        {
            if (await LocalIdForAsync(httpContext, AuthSchemes.PatientCookie) is not { } localId)
            {
                return Results.Unauthorized();
            }

            var errors = request.Validate(DateOnly.FromDateTime(DateTime.UtcNow));
            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            var account = await db.PatientAccounts.SingleOrDefaultAsync(a => a.Id == localId, cancellationToken);
            if (account is null)
            {
                return Results.NotFound();
            }

            account.FirstName = ProfileText.Clean(request.FirstName)!;
            account.LastName = ProfileText.Clean(request.LastName)!;
            account.Phone = ProfileText.Clean(request.Phone);
            account.DateOfBirth = request.DateOfBirth;
            account.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        });
    }

    private static async Task<Guid?> LocalIdForAsync(HttpContext httpContext, string cookieScheme)
    {
        var result = await httpContext.AuthenticateAsync(cookieScheme);
        return result.Succeeded ? result.Principal!.LocalIdOrNull() : null;
    }
}
