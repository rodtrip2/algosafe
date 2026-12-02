using Algosafe.Core.Services;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Fleet;

/// <summary>Une source de réglages imposés à une personne, pour l'afficher (« Membres »).</summary>
public sealed record SettingsOrigin(string Label, FleetSettings Settings);

/// <summary>
/// Réglages imposés à une personne (0.17.0), du plus faible au plus fort : responsables de ses services (le plus strict
/// l'emporte entre deux services), puis installateur (parc, groupes, réglages individuels). La stratégie de groupe Windows
/// du poste passe encore devant, à l'application.
/// </summary>
public static class MemberSettings
{
    public static FleetSettings Effective(FleetRecord? fleet, ServiceListRecord? services, string? sid) =>
        (services?.SettingsFor(sid) ?? FleetSettings.None).With(fleet?.For(sid) ?? FleetSettings.None);

    /// <summary>Chaque source non vide, dans l'ordre d'application.</summary>
    public static IReadOnlyList<SettingsOrigin> Origins(FleetRecord? fleet, ServiceListRecord? services, string sid)
    {
        var list = new List<SettingsOrigin>();
        if (services is not null)
            foreach (var s in services.Services.Where(s => s.Members.Contains(sid)))
                if (s.SettingsOf(sid) is { IsEmpty: false } fs) list.Add(new(T($"Service « {s.Name} »", $"Department \"{s.Name}\""), fs));
        if (fleet is not null)
        {
            if (!fleet.Settings.IsEmpty) list.Add(new(T("Parc", "Fleet"), fleet.Settings));
            foreach (var e in fleet.Exceptions.Where(e => e.Sids.Contains(sid))) list.Add(new(T($"Groupe « {e.Label} »", $"Group \"{e.Label}\""), e.Settings));
            if (fleet.Person(sid) is { } p) list.Add(new(T("Réglages individuels", "Individual settings"), p.Settings));
        }
        return list;
    }

    /// <summary>Personnes à lister : membres et responsables des services, installateurs, personnes citées par le parc.</summary>
    public static IReadOnlyList<string> KnownPeople(FleetRecord? fleet, ServiceListRecord? services, IEnumerable<string>? others = null)
    {
        var sids = new List<string>();
        if (services is not null)
        {
            sids.Add(services.PoleSid);
            sids.AddRange(services.PoleList.Select(p => p.CadreSid));
            foreach (var s in services.Services) { sids.Add(s.CadreSid); sids.AddRange(s.Members); }
        }
        if (fleet is not null)
        {
            sids.AddRange(fleet.Installers.Select(i => i.Sid));
            sids.AddRange(fleet.Exceptions.SelectMany(e => e.Sids));
            sids.AddRange(fleet.PeopleList.Select(p => p.Sid));
        }
        if (others is not null) sids.AddRange(others);
        return sids.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToList();
    }

    /// <summary>Rôles d'une personne (responsable des services, de pôle, de service, membre, installateur).</summary>
    public static IReadOnlyList<string> Roles(FleetRecord? fleet, ServiceListRecord? services, string sid)
    {
        var roles = new List<string>();
        if (services is not null)
        {
            if (services.PoleSid == sid) roles.Add(T("responsable des services", "departments manager"));
            foreach (var p in services.PoleList.Where(p => p.CadreSid == sid)) roles.Add(T($"responsable du pôle « {p.Name} »", $"manager of the \"{p.Name}\" pole"));
            foreach (var s in services.Services.Where(s => s.CadreSid == sid)) roles.Add(T($"responsable de « {s.Name} »", $"manager of \"{s.Name}\""));
            foreach (var s in services.Services.Where(s => s.Members.Contains(sid)))
                roles.Add(s.IsShared(sid) ? T($"identifiant partagé de « {s.Name} »", $"shared account of \"{s.Name}\"") : T($"membre de « {s.Name} »", $"member of \"{s.Name}\""));
        }
        if (fleet?.Installer(sid) is not null) roles.Add(T("installateur", "installer"));
        return roles;
    }
}
