using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Baird.Models;

namespace Baird.Services
{
    public interface IWatchlistService
    {
        Task AddAsync(string id);
        Task RemoveAsync(string id);
        Task<HashSet<string>> GetWatchlistIdsAsync();
        bool IsOnWatchlist(string id);
        event EventHandler? WatchlistUpdated;
    }

    /// <summary>
    /// The watchlist, kept in ~/.baird/watchlist.json. Used from the UI thread (the TV) and from pool threads (the phone app), so
    /// the set is only touched under a lock, and saves are one at a time, each writing the latest state.
    /// </summary>
    public class JsonWatchlistService : IWatchlistService
    {
        private readonly string _filePath;
        private readonly HashSet<string> _watchlistCache;
        private readonly object _gate = new();
        private readonly SemaphoreSlim _saving = new(1, 1);
        public event EventHandler? WatchlistUpdated;

        public JsonWatchlistService()
            : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".baird", "watchlist.json"))
        {
        }

        public JsonWatchlistService(string filePath)
        {
            var folder = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(folder) && !Directory.Exists(folder))
            {
                Directory.CreateDirectory(folder);
            }
            _filePath = filePath;
            _watchlistCache = LoadWatchlist();
        }

        private HashSet<string> LoadWatchlist()
        {
            if (!File.Exists(_filePath)) return new HashSet<string>();
            try
            {
                var json = File.ReadAllText(_filePath);
                var list = JsonSerializer.Deserialize(json, BairdJsonContext.Default.ListString);
                return list != null ? new HashSet<string>(list) : new HashSet<string>();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[WatchlistService] Error loading watchlist: {ex.Message} - Starting with empty watchlist");
                return new HashSet<string>();
            }
        }

        private async Task SaveWatchlistAsync()
        {
            await _saving.WaitAsync();
            try
            {
                List<string> snapshot;
                lock (_gate) snapshot = _watchlistCache.ToList(); // taken once it's this save's turn: the latest state
                var json = JsonSerializer.Serialize(snapshot, BairdJsonContext.Default.ListString);
                await File.WriteAllTextAsync(_filePath, json);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[WatchlistService] Error saving watchlist: {ex}");
            }
            finally { _saving.Release(); }
        }

        public async Task AddAsync(string id)
        {
            bool added;
            lock (_gate) added = _watchlistCache.Add(id);
            if (!added) return;
            await SaveWatchlistAsync();
            WatchlistUpdated?.Invoke(this, EventArgs.Empty);
        }

        public async Task RemoveAsync(string id)
        {
            bool removed;
            lock (_gate) removed = _watchlistCache.Remove(id);
            if (removed)
            {
                await SaveWatchlistAsync();
                WatchlistUpdated?.Invoke(this, EventArgs.Empty);
            }
        }

        public Task<HashSet<string>> GetWatchlistIdsAsync()
        {
            lock (_gate) return Task.FromResult(new HashSet<string>(_watchlistCache));
        }

        public bool IsOnWatchlist(string id)
        {
            lock (_gate) return _watchlistCache.Contains(id);
        }
    }
}
