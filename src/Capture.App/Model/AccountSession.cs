using Capture.Core;
using Capture.Core.Api;
using Capture.Core.Auth;
using Capture.Core.Store;

namespace Capture.App;

/// <summary>
/// The account (BEHAVIOR.md §11): signs in and out, loads /me, refreshes it when stale, and signs out
/// when the server says the token was revoked.
/// </summary>
internal sealed class AccountSession(IAppModelState model, ITokenStore tokens, ICaptureApi api, UploadQueue queue,
    CaptureEngine engine, RealtimeRunner realtime)
{
    public const string TokenSaveFailed = "Couldn't save the sign-in to Credential Manager.";

    /// <summary>Signs in and stores the device token. False on failure, with <see cref="IAppModelState.SignInError"/> set.</summary>
    public async Task<bool> SignInAsync(string email, string password, string deviceName)
    {
        model.SignInBusy = true;
        model.SignInError = null;
        try
        {
            email = email.Trim();
            var result = await api.SignInAsync(email, password, deviceName);
            try { tokens.Save(result.Token); }
            catch (Exception e)
            {
                Log.Error("sign-in not saved to Credential Manager: {E}", e);
                model.SignInError = TokenSaveFailed;
                return false;
            }
            model.SetSignedIn(true);
            model.Account = new Account(email, result.EmailVerified);
            queue.ResumeAfterSignIn();
            await LoadAccountAsync();
            if (model.Running) realtime.Start();
            return true;
        }
        catch (ApiException e)
        {
            model.SignInError = SignInMessage(e);
            return false;
        }
        finally { model.SignInBusy = false; }
    }

    /// <summary>Forgets the token here; no API call. Captures stay, and queued ones wait for the next sign-in.</summary>
    public void SignOut()
    {
        tokens.Delete();
        model.Account = null;
        model.SetSignedIn(false);
        AppModel.Fire(realtime.StopAsync, "stopping live updates");
    }

    /// <summary>Reads /me: a 401 signs out; offline keeps what's known ("Signed in (offline)").</summary>
    public async Task LoadAccountAsync()
    {
        try
        {
            var me = await api.MeAsync();
            model.Post(() => model.Account = me);
            if (me.EmailVerified) queue.Kick();
        }
        catch (ApiException e) when (e.Kind == ApiErrorKind.Unauthorized)
        {
            model.Post(SignOut);
        }
        catch (ApiException)
        {
            model.Post(() => { if (model.Account is null && tokens.Read() is not null) model.Account = new Account("", true); });
        }
    }

    /// <summary>After each upload step: a revoked token signs out; a finished upload refreshes a stale account.</summary>
    public async Task AfterRecordChangeAsync(CaptureRecord record)
    {
        await SignOutIfTokenRevokedAsync();
        if (record.Status == CaptureStatus.Uploaded) await RefreshAccountIfStaleAsync();
    }

    /// <summary>
    /// A 401 from the queue usually means the token was revoked on the web, but it can come from a
    /// request that left before a fresh sign-in: ask the server before deleting anything.
    /// </summary>
    public async Task SignOutIfTokenRevokedAsync()
    {
        if (!queue.SignedOut || tokens.Read() is null) return;
        try
        {
            await api.MeAsync();
            queue.ResumeAfterSignIn();
        }
        catch (ApiException e) when (e.Kind == ApiErrorKind.Unauthorized)
        {
            model.Post(SignOut);
            engine.Announce(HudMessages.SignedOut);
        }
        catch (ApiException) { /* offline: the next kick or sign-in sorts it out */ }
    }

    /// <summary>After an offline launch, or while waiting on verification, the account details are stale.</summary>
    public async Task RefreshAccountIfStaleAsync()
    {
        if (model.Account is { } a && (a.Email.Length == 0 || !a.EmailVerified)) await LoadAccountAsync();
    }

    public static string SignInMessage(ApiException e) => e.Kind switch
    {
        ApiErrorKind.InvalidLogin => "That email and password don't match an account.",
        ApiErrorKind.RateLimited => "Too many sign-in attempts. Wait 15 minutes and try again.",
        ApiErrorKind.Network => "Can't reach api.sampleimages.com. Check your connection.",
        _ => "Sign-in failed. Try again in a minute.",
    };
}
