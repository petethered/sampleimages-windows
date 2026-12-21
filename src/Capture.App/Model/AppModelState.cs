using Capture.Core.Api;

namespace Capture.App;

/// <summary>
/// The parts of <see cref="AppModel"/>'s state that <see cref="AccountSession"/>, <see cref="RealtimeRunner"/>
/// and <see cref="SnipCoordinator"/> read and write. The views bind to these on the model, so they stay there;
/// the pieces reach them through this rather than holding the whole model.
/// </summary>
internal interface IAppModelState
{
    Account? Account { get; set; }
    bool SignInBusy { get; set; }
    string? SignInError { get; set; }
    bool Live { get; set; }
    string? HotkeyNotice { get; set; }
    bool Paused { get; }

    /// <summary>Between <see cref="AppModel.Start"/> and <see cref="AppModel.StopAsync"/>.</summary>
    bool Running { get; }

    /// <summary>Sets <see cref="AppModel.SignedIn"/>, the engine's copy of it, and the tray state.</summary>
    void SetSignedIn(bool value);

    /// <summary>Runs a state change on the UI thread.</summary>
    void Post(Action action);
}
