using Log4YM.Contracts.Api;
using Log4YM.Contracts.Models;

namespace Log4YM.Server.Services;

public interface IQsoService
{
    Task<QsoResponse?> GetByIdAsync(string id);
    Task<PaginatedQsoResponse> GetQsosAsync(QsoSearchRequest request);
    Task<QsoResponse> CreateAsync(CreateQsoRequest request);

    /// <summary>
    /// Save an already-built QSO (e.g. parsed from ADIF sent by WSJT-X), with the same
    /// side effects as <see cref="CreateAsync"/>: spot-status update and SignalR broadcast.
    /// </summary>
    Task<QsoResponse> CreateFromQsoAsync(Qso qso);

    /// <summary>
    /// Find an existing QSO with the same callsign, band and mode whose start time is
    /// within <paramref name="window"/> of this one. Returns null when there is none.
    /// </summary>
    Task<QsoResponse?> FindDuplicateAsync(Qso qso, TimeSpan window);
    Task<QsoResponse?> UpdateAsync(string id, UpdateQsoRequest request);
    Task<bool> DeleteAsync(string id);
    Task<QsoStatistics> GetStatisticsAsync();
}
