// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net;
using FrogVXLAN.Networking;
using FrogVXLAN.WireGuard;

namespace FrogVXLAN.Processes;

/// <summary>The networks overlap another connection and the user has not chosen yet what to do about it.</summary>
public sealed class UnresolvedCollisionException(string description) : Exception(T("Sieci się pokrywają. ", "Networks overlap. ") + description + T(" Włącz ten tunel ręcznie i wybierz, co zrobić.", " Turn this tunnel on manually and choose what to do."));

/// <summary>Connecting without a user at the screen, in the window and in the service: uses only what the user has already chosen.</summary>
public static class ConnectPlan
{
    public static WorkerRequest Automatic(TunnelProfile p, string adapter, Action<string> log)
    {
        if (p.Vxlan != null && AdapterInstaller.Find() == null) throw new InvalidOperationException(T("Nie ma karty VXLAN. Załóż ją w ustawieniach.", "There is no VXLAN adapter. Create it in Settings."));
        var z = new WorkerRequest { Name = p.Name, Id = p.Id, WireGuardConfigText = p.ConfigText, Vxlan = p.Vxlan };
        if (!p.HasWireGuard) return z;
        WireGuardConfig k = WireGuardConfig.Parse(z.WireGuardConfigText);
        z.ApplyDns = p.Vxlan == null || !p.RouteOnlyVtep;
        Settle(z, p, p.RoutesFor(k), [.. k.Addresses.Select(a => a.Network)], RouteCollisions.Occupied(adapter), RouteCollisions.ProtectedAddresses(), RouteCollisions.Gateways(), log);
        return z;
    }

    internal static void Settle(WorkerRequest z, TunnelProfile p, List<IPNetwork> routes, IPNetwork[] addresses, List<OccupiedNetwork> occupied, HashSet<IPAddress> protectedAddresses, HashSet<IPAddress> gateways, Action<string> log)
    {
        var (collisions, accepted) = RouteCollisions.Split(RouteCollisions.FindForNew(routes, addresses, occupied), p.ApprovedOverlaps, gateways);
        foreach (RouteCollision k in accepted) log(T($"{k.Notice} Tak wybrano poprzednio.", $"{k.Notice} This is what you chose before."));
        if (collisions.Count > 0)
        {
            IPNetwork[] colliding = [.. collisions.Select(x => x.New).Distinct()];
            List<IPAddress> selected = RouteCollisions.ChosenBefore(p, colliding, protectedAddresses);
            if (selected.Count == 0 || RouteCollisions.ValidateAddresses(selected, routes, protectedAddresses, occupied) != null) throw new UnresolvedCollisionException(string.Join(" ", collisions.Select(k => k.Description)));
            log(T($"Używam adresów wybranych poprzednio: {string.Join(", ", selected)}.", $"Using the addresses chosen before: {string.Join(", ", selected)}."));
            routes = RouteCollisions.Narrow(routes, colliding, selected);
            z.UseHostPrefixes = addresses.Any(a => colliding.Any(s => s.ContainsNetwork(a)));
        }
        z.Routes = [.. routes.Select(s => s.ToString())];
    }
}
