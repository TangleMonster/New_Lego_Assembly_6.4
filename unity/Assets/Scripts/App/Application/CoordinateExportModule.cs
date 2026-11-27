using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Lego.Core.Domain;
using Lego.Core.Messaging;
using Lego.Core.Ports;

namespace Lego.Application
{
    /// <summary>
    /// FEATURE 9: one-time coordinate export. On ExportCoordinatesCommand (editor/debug-triggered) it asks
    /// the scene (<see cref="IStepCoordinateSource"/>, implemented by StepView) for each step's
    /// rotation-invariant representative centroids and POSTs them once to /coordinates/store. A pure POCO —
    /// the geometry lives behind the port.
    /// </summary>
    public sealed class CoordinateExportModule : IDisposable
    {
        readonly IServerGateway _server;
        readonly IStepCoordinateSource _coords;
        readonly IRunLogger _log;
        readonly IDisposable _sub;

        public CoordinateExportModule(MessageBus bus, IServerGateway server, IStepCoordinateSource coords, IRunLogger log)
        {
            _server = server; _coords = coords; _log = log;
            _sub = bus.Subscribe<ExportCoordinatesCommand>(_ => Export());
        }

        public void Export() => _ = ExportAsync();

        public async Task ExportAsync()
        {
            if (_coords == null) { _log?.Log("Coord export: no scene coordinate source wired"); return; }

            List<StepCoordinates> steps = _coords.BuildAllStepCoordinates();
            int totalPieces = 0;
            if (steps != null)
                foreach (StepCoordinates s in steps)
                    totalPieces += s.Pieces?.Count ?? 0;

            _log?.Log($"Coord export: {steps?.Count ?? 0} steps ({totalPieces} pieces) → /coordinates/store");
            await _server.StoreCoordinatesAsync(steps);
        }

        public void Dispose() => _sub?.Dispose();
    }
}
