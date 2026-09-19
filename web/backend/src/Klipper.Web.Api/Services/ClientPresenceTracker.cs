namespace Klipper.Web.Api.Services;

/// <summary>
/// Számon tartja, hány böngészőfül tartja nyitva az élő eseményfolyamot.
/// </summary>
/// <remarks>
/// A jelenlét jelzésére szándékosan a már meglévő SSE-kapcsolatot
/// (<c>/api/events/source-root</c>) használjuk, és nem külön szívverés-hívást:
/// a fül bezárásakor a böngésző azonnal elejti a HTTP-kapcsolatot, amit az
/// ASP.NET a kérés megszakításaként jelez. Így nincs mit külön karbantartani a
/// kliensen, és nem lehet elfelejteni elküldeni a „bezártam” üzenetet.
/// </remarks>
public sealed class ClientPresenceTracker
{
    private readonly object _gate = new();

    private int _activeClients;
    private int _activeOperations;
    private bool _everConnected;
    private DateTimeOffset _lastChangeUtc = DateTimeOffset.UtcNow;

    /// <summary>A pillanatnyilag nyitva lévő eseményfolyamok száma.</summary>
    public int ActiveClients
    {
        get
        {
            lock (_gate)
            {
                return _activeClients;
            }
        }
    }

    /// <summary>
    /// A háttérben futó, megszakíthatatlanul befejezendő műveletek száma.
    /// Ilyen például a teljes klipcsomag exportja és feltöltése.
    /// </summary>
    public int ActiveOperations
    {
        get
        {
            lock (_gate)
            {
                return _activeOperations;
            }
        }
    }

    /// <summary>Igaz, ha a indulás óta legalább egyszer csatlakozott egy fül.</summary>
    public bool EverConnected
    {
        get
        {
            lock (_gate)
            {
                return _everConnected;
            }
        }
    }

    /// <summary>Az utolsó csatlakozás vagy lecsatlakozás időpontja.</summary>
    public DateTimeOffset LastChangeUtc
    {
        get
        {
            lock (_gate)
            {
                return _lastChangeUtc;
            }
        }
    }

    public IDisposable Track()
    {
        lock (_gate)
        {
            _activeClients++;
            _everConnected = true;
            _lastChangeUtc = DateTimeOffset.UtcNow;
        }

        return new Registration(this);
    }

    public IDisposable TrackOperation()
    {
        lock (_gate)
        {
            _activeOperations++;
            _lastChangeUtc = DateTimeOffset.UtcNow;
        }

        return new OperationRegistration(this);
    }

    private void Release()
    {
        lock (_gate)
        {
            if (_activeClients > 0)
            {
                _activeClients--;
            }

            _lastChangeUtc = DateTimeOffset.UtcNow;
        }
    }

    private void ReleaseOperation()
    {
        lock (_gate)
        {
            if (_activeOperations > 0)
            {
                _activeOperations--;
            }

            _lastChangeUtc = DateTimeOffset.UtcNow;
        }
    }

    private sealed class Registration(ClientPresenceTracker owner) : IDisposable
    {
        private ClientPresenceTracker? _owner = owner;

        public void Dispose()
        {
            // Egy kapcsolat kétszeri elengedése ne vigye negatívba a számlálót.
            Interlocked.Exchange(ref _owner, null)?.Release();
        }
    }

    private sealed class OperationRegistration(ClientPresenceTracker owner) : IDisposable
    {
        private ClientPresenceTracker? _owner = owner;

        public void Dispose()
        {
            Interlocked.Exchange(ref _owner, null)?.ReleaseOperation();
        }
    }
}
