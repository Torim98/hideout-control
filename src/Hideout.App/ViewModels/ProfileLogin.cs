using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Hideout.Core;
using Hideout.Shared;

namespace Hideout.App.ViewModels;

public sealed record ProfileChoice(ProfileEntry Entry)
{
    public override string ToString() => $"{Entry.Name ?? Entry.Login}{(Entry.Locked ? " · geschützt" : "")}";
}

/// <summary>Karte „Dein Profil“ unter „Spielen“: Kennwort festlegen und diesen PC anmelden.</summary>
public sealed partial class ProfileLoginViewModel(ShellViewModel shell, Func<HideoutClient> connect) : ObservableObject
{
    public ObservableCollection<ProfileChoice> Profiles { get; } = [];
    [ObservableProperty] public partial bool Available { get; set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsOpen), nameof(NeedsLogin), nameof(SignedIn), nameof(Status), nameof(HasSelection))] public partial ProfileChoice? Selected { get; set; }
    [ObservableProperty] public partial string Password { get; set; } = "";
    [ObservableProperty] public partial string Wanted { get; set; } = "";
    [ObservableProperty] public partial string Repeated { get; set; } = "";

    public bool HasSelection => Selected is not null;
    public bool IsOpen => Selected is { Entry.Locked: false };
    public bool SignedIn => Selected is { Entry: { Locked: true, Id: var id } } && shell.Settings.ProfileTokens.ContainsKey(id);
    public bool NeedsLogin => Selected is { Entry.Locked: true } && !SignedIn;
    public string Status => Selected is null ? "Wähle dein Profil, um es mit einem Kennwort zu schützen oder diesen PC anzumelden."
        : IsOpen ? "Ohne Kennwort. Jeder in der Runde kann dieses Profil starten."
        : SignedIn ? "Geschützt, dieser PC ist angemeldet. Starte das Spiel immer über Hideout Control." : "Geschützt. Mit dem Kennwort meldest du diesen PC an, das ist nur einmal nötig.";

    partial void OnSelectedChanged(ProfileChoice? value) => Clear();
    private void Clear() => (Password, Wanted, Repeated) = ("", "", "");

    public async Task Load(HideoutClient client)
    {
        List<ProfileEntry> entries;
        // Ein Server mit älterer Mod kennt den Schutz nicht
        try { entries = await client.Profiles(); } catch (HideoutException) { Hide(); return; }
        await SignIn(client, entries);
        var before = Selected?.Entry.Id;
        Profiles.Clear();
        foreach (var entry in entries) Profiles.Add(new ProfileChoice(entry));
        Selected = Profiles.FirstOrDefault(choice => choice.Entry.Id == before) ?? Profiles.FirstOrDefault(choice => shell.Settings.ProfileTokens.ContainsKey(choice.Entry.Id));
        Available = Profiles.Count > 0;
    }

    public void Hide() => Available = false;

    /// <summary>Meldet diesen PC beim Server an, auch direkt vor dem Spielstart. Ungültig gewordene Anmeldungen fallen weg.</summary>
    /// <returns>Profile, bei denen das Kennwort neu nötig ist.</returns>
    public async Task<List<string>> SignIn(HideoutClient client, List<ProfileEntry>? entries = null)
    {
        var lost = new List<string>();
        if (shell.Settings.ProfileTokens.Count == 0) return lost;
        entries ??= await client.Profiles();
        foreach (var (id, token) in shell.Settings.ProfileTokens.ToList())
        {
            // Unbekannte Profile gehören zu einem anderen Server
            if (entries.Find(entry => entry.Id == id) is not { } entry) continue;
            if (entry.Locked && (await client.Login(new ProfileLogin(id, null, token))).Result == ProfileResult.Done) continue;
            Remember(id, null);
            if (entry.Locked) lost.Add(entry.Name ?? entry.Login);
        }
        return lost;
    }

    private void Remember(string id, string? token)
    {
        var tokens = new Dictionary<string, string>(shell.Settings.ProfileTokens);
        if (token is null) tokens.Remove(id); else tokens[id] = token;
        shell.Update(settings => settings with { ProfileTokens = tokens });
    }

    [RelayCommand] private Task SignInNow() => Send(client => client.Login(new ProfileLogin(Selected!.Entry.Id, Password, null)), "Dieser PC ist angemeldet.");
    [RelayCommand] private Task Protect() => Send(client =>
    {
        if (Wanted.Length < ProfileLock.Shortest) throw new HideoutException($"Das Kennwort braucht mindestens {ProfileLock.Shortest} Zeichen");
        if (Wanted != Repeated) throw new HideoutException("Die beiden Kennwörter sind verschieden");
        return client.ChangeProfile(new ProfilePassword(Selected!.Entry.Id, Password, Wanted));
    }, "Kennwort festgelegt. Das Profil startet nur noch auf angemeldeten PCs. Hast du es vergessen, kann der Host den Schutz aufheben.");
    [RelayCommand] private Task Unprotect() => Send(client => client.ChangeProfile(new ProfilePassword(Selected!.Entry.Id, Password, null)), "Der Schutz ist aufgehoben.");

    private Task Send(Func<HideoutClient, Task<ProfileAnswer>> action, string done) => shell.Guard(async () =>
    {
        if (Selected is not { Entry.Id: var id }) return;
        using var client = connect();
        var answer = await action(client);
        if (answer.Result != ProfileResult.Done) throw new HideoutException(answer.Result switch
        {
            ProfileResult.WrongPassword => "Das Kennwort ist falsch",
            ProfileResult.TooManyTries => "Zu viele Versuche. Bitte eine Minute warten.",
            ProfileResult.TooShort => $"Das Kennwort braucht mindestens {ProfileLock.Shortest} Zeichen",
            _ => "Der Stand hat sich geändert. Bitte neu prüfen.",
        });
        Remember(id, answer.Token);
        await Load(client);
        OnPropertyChanged(string.Empty);
        Clear();
        shell.Show(done);
    });
}
