using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RobloxFleetManager.Models;
using RobloxFleetManager.Services;

namespace RobloxFleetManager.UI;

public sealed class RobloxGameEntry
{
    public long PlaceId { get; init; }
    public long UniverseId { get; init; }
    public string Name { get; init; } = string.Empty;
    public long PlayerCount { get; init; }
    public string IconUrl { get; set; } = string.Empty;
}

public sealed class PublicServerEntry
{
    public string Id { get; init; } = string.Empty;
    public int Playing { get; init; }
    public int MaxPlayers { get; init; }
    public int Ping { get; init; }
    public double Fps { get; init; }
    public string PlayersDisplay => $"{Playing} / {MaxPlayers}";
    public string PingDisplay => $"{Ping} ms";
    public string FpsDisplay => $"{Fps:F0}";
}

public partial class GamesBrowserWindow : Window
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    private readonly ConfigStore _configStore;
    private readonly long _currentPlaceId;
    private readonly List<RobloxGameEntry> _loadedGames = new();
    private string _sessionId = Guid.NewGuid().ToString();
    private string? _nextPageToken;
    private string _activeSearchQuery = string.Empty;
    private bool _isExploreMode = true;

    public event Action<long, string, bool>? PlaceSelected; // placeId, jobId, launchNow

    public GamesBrowserWindow(ConfigStore configStore, long currentPlaceId, int initialTab = 0)
    {
        InitializeComponent();
        _configStore = configStore;
        _currentPlaceId = currentPlaceId;

        ServersPlaceIdBox.Text = currentPlaceId > 0 ? currentPlaceId.ToString() : "";
        MainTabs.SelectedIndex = Math.Clamp(initialTab, 0, 2);

        SortCombo.ItemsSource = new[]
        {
            "top-trending",
            "top-playing-now",
            "up-and-coming",
            "fun-with-friends",
            "top-revisited"
        };
        SortCombo.SelectedIndex = 0;

        RefreshFavoritesUi();
        if (currentPlaceId > 0)
            _ = LoadServersAsync(currentPlaceId);
    }

    private async Task LoadExploreGamesAsync(string sortId, bool append = false)
    {
        try
        {
            if (!append)
            {
                _sessionId = Guid.NewGuid().ToString();
                _nextPageToken = null;
                _activeSearchQuery = string.Empty;
                _isExploreMode = true;
                _loadedGames.Clear();
                GamesStatusLbl.Text = $"Loading '{sortId}' games...";
                LoadMoreGamesBtn.Visibility = Visibility.Collapsed;
            }

            string url = $"https://apis.roblox.com/explore-api/v1/get-sort-content?sessionId={_sessionId}&sortId={Uri.EscapeDataString(sortId)}";
            if (append && !string.IsNullOrEmpty(_nextPageToken))
                url += $"&pageToken={Uri.EscapeDataString(_nextPageToken)}";

            string json = await Http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);

            _nextPageToken = doc.RootElement.TryGetProperty("nextPageToken", out var pt) && pt.ValueKind == JsonValueKind.String
                ? pt.GetString()
                : null;

            var newlyAdded = new List<RobloxGameEntry>();
            if (doc.RootElement.TryGetProperty("games", out var gamesArr))
            {
                foreach (var g in gamesArr.EnumerateArray())
                {
                    long pid = g.TryGetProperty("rootPlaceId", out var rp) ? rp.GetInt64() : 0;
                    long uid = g.TryGetProperty("universeId", out var uv) ? uv.GetInt64() : 0;
                    string name = g.TryGetProperty("name", out var nm) ? (nm.GetString() ?? "Game") : "Game";
                    long pc = g.TryGetProperty("playerCount", out var pl) ? pl.GetInt64() : 0;
                    if (pid > 0 && !_loadedGames.Any(x => x.PlaceId == pid))
                    {
                        var entry = new RobloxGameEntry { PlaceId = pid, UniverseId = uid, Name = name, PlayerCount = pc };
                        _loadedGames.Add(entry);
                        newlyAdded.Add(entry);
                    }
                }
            }

            await PopulateGameIconsAsync(newlyAdded);
            RenderGamesGrid(null);
            GamesStatusLbl.Text = $"Showing {_loadedGames.Count} game(s) ({sortId})";
            LoadMoreGamesBtn.Visibility = !string.IsNullOrEmpty(_nextPageToken) ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            GamesStatusLbl.Text = "Failed to load games: " + ex.Message;
        }
    }

    private static async Task PopulateGameIconsAsync(List<RobloxGameEntry> items)
    {
        var allIds = items.Where(x => x.UniverseId > 0 && string.IsNullOrEmpty(x.IconUrl))
            .Select(x => x.UniverseId)
            .Distinct()
            .ToList();
        if (allIds.Count == 0) return;

        for (int offset = 0; offset < allIds.Count; offset += 50)
        {
            var batch = allIds.Skip(offset).Take(50).ToList();
            try
            {
                string url = $"https://thumbnails.roblox.com/v1/games/icons?universeIds={string.Join(",", batch)}&returnPolicy=PlaceHolder&size=150x150&format=Png&isCircular=false";
                string json = await Http.GetStringAsync(url);
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("data", out var dataArr)) continue;

                var map = new Dictionary<long, string>();
                foreach (var d in dataArr.EnumerateArray())
                {
                    long tid = d.TryGetProperty("targetId", out var t) ? t.GetInt64() : 0;
                    string img = d.TryGetProperty("imageUrl", out var u) ? (u.GetString() ?? "") : "";
                    if (tid > 0 && !string.IsNullOrEmpty(img))
                        map[tid] = img;
                }
                foreach (var item in items)
                {
                    if (map.TryGetValue(item.UniverseId, out var u))
                        item.IconUrl = u;
                }
            }
            catch { }
        }
    }

    private void RenderGamesGrid(string? localFilter)
    {
        GamesWrapPanel.Children.Clear();
        string q = localFilter?.Trim() ?? "";
        var list = string.IsNullOrEmpty(q)
            ? _loadedGames.AsEnumerable()
            : _loadedGames.Where(g => g.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || g.PlaceId.ToString().Contains(q, StringComparison.OrdinalIgnoreCase));

        foreach (var g in list)
            GamesWrapPanel.Children.Add(BuildGameCard(g.Name, g.PlaceId, g.UniverseId, g.IconUrl, $"{g.PlayerCount:N0} playing · {g.PlaceId}", isFavoriteCard: false));
    }

    private Border BuildGameCard(string name, long placeId, long universeId, string iconUrl, string subLine, bool isFavoriteCard)
    {
        var card = new Border
        {
            Width = 158,
            Margin = new Thickness(6),
            Padding = new Thickness(8),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1)
        };
        card.SetResourceReference(Border.BackgroundProperty, "BgCard");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderColor");

        var stack = new StackPanel();
        var imgBox = new Border
        {
            Width = 138,
            Height = 122,
            CornerRadius = new CornerRadius(6),
            ClipToBounds = true,
            Margin = new Thickness(0, 0, 0, 7)
        };
        imgBox.SetResourceReference(Border.BackgroundProperty, "BgSurfaceAlt");
        if (!string.IsNullOrEmpty(iconUrl))
        {
            try
            {
                imgBox.Child = new Image
                {
                    Source = new BitmapImage(new Uri(iconUrl)),
                    Stretch = Stretch.UniformToFill
                };
            }
            catch { }
        }
        stack.Children.Add(imgBox);

        var titleLbl = new TextBlock
        {
            Text = name,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = $"{name} (PlaceId: {placeId})"
        };
        titleLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        stack.Children.Add(titleLbl);

        var subLbl = new TextBlock
        {
            Text = subLine,
            FontSize = 10.5,
            Margin = new Thickness(0, 2, 0, 6)
        };
        subLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
        stack.Children.Add(subLbl);

        var btnRow = new WrapPanel { Orientation = Orientation.Horizontal };
        var useBtn = new Button { Content = "Insert", Style = (Style)Application.Current.Resources["SmallActionBtn"], Padding = new Thickness(7, 3, 7, 3), Margin = new Thickness(0, 0, 4, 0) };
        useBtn.Click += (_, _) => PlaceSelected?.Invoke(placeId, "", false);

        var joinBtn = new Button { Content = "Join", Style = (Style)Application.Current.Resources["PrimaryBtn"], Padding = new Thickness(8, 3, 8, 3), FontSize = 11, Margin = new Thickness(0, 0, 4, 0) };
        joinBtn.Click += (_, _) => PlaceSelected?.Invoke(placeId, "", true);

        btnRow.Children.Add(useBtn);
        btnRow.Children.Add(joinBtn);

        if (isFavoriteCard)
        {
            var rmBtn = new Button { Content = "✕", Style = (Style)Application.Current.Resources["SmallActionBtn"], Padding = new Thickness(6, 3, 6, 3) };
            rmBtn.Click += (_, _) =>
            {
                _configStore.Config.SavedPlaces.RemoveAll(p => p.PlaceId == placeId);
                _configStore.Save();
                RefreshFavoritesUi();
            };
            btnRow.Children.Add(rmBtn);
        }
        else
        {
            var favBtn = new Button { Content = "★", Style = (Style)Application.Current.Resources["SmallActionBtn"], Padding = new Thickness(6, 3, 6, 3), ToolTip = "Save to Favorites" };
            favBtn.Click += (_, _) => AddFavoritePlace(placeId, name, universeId, iconUrl);
            btnRow.Children.Add(favBtn);
        }

        stack.Children.Add(btnRow);
        card.Child = stack;
        return card;
    }

    private void AddFavoritePlace(long placeId, string name, long universeId = 0, string iconUrl = "")
    {
        if (placeId <= 0) return;
        _configStore.Config.SavedPlaces.RemoveAll(p => p.PlaceId == placeId);
        _configStore.Config.SavedPlaces.Insert(0, new SavedPlaceEntry
        {
            PlaceId = placeId,
            Name = string.IsNullOrWhiteSpace(name) ? $"Place {placeId}" : name,
            UniverseId = universeId,
            IconUrl = iconUrl
        });
        _configStore.Save();
        RefreshFavoritesUi();
    }

    private async void RefreshFavoritesUi()
    {
        var favs = _configStore.Config.SavedPlaces;
        FavListGrid.ItemsSource = null;
        FavListGrid.ItemsSource = favs;

        // Fetch icons for any saved favorites missing an IconUrl
        foreach (var fav in favs.Where(f => string.IsNullOrEmpty(f.IconUrl) && f.PlaceId > 0).ToList())
        {
            try
            {
                if (fav.UniverseId <= 0)
                {
                    string uJson = await Http.GetStringAsync($"https://apis.roblox.com/universes/v1/places/{fav.PlaceId}/universe");
                    using var uDoc = JsonDocument.Parse(uJson);
                    if (uDoc.RootElement.TryGetProperty("universeId", out var uidEl))
                        fav.UniverseId = uidEl.GetInt64();
                }
                if (fav.UniverseId > 0)
                {
                    var tmp = new List<RobloxGameEntry> { new() { PlaceId = fav.PlaceId, UniverseId = fav.UniverseId } };
                    await PopulateGameIconsAsync(tmp);
                    if (!string.IsNullOrEmpty(tmp[0].IconUrl))
                        fav.IconUrl = tmp[0].IconUrl;
                }
            }
            catch { }
        }
        _configStore.Save();

        FavGridPanel.Children.Clear();
        foreach (var fav in favs)
            FavGridPanel.Children.Add(BuildGameCard(fav.Name, fav.PlaceId, fav.UniverseId, fav.IconUrl, $"Place {fav.PlaceId}", isFavoriteCard: true));
    }

    private static async Task<(long universeId, string title, long playing)> FetchPlaceDetailsAsync(long placeId)
    {
        try
        {
            string uJson = await Http.GetStringAsync($"https://apis.roblox.com/universes/v1/places/{placeId}/universe");
            using var uDoc = JsonDocument.Parse(uJson);
            long uid = uDoc.RootElement.TryGetProperty("universeId", out var uidEl) ? uidEl.GetInt64() : 0;
            if (uid > 0)
            {
                string gJson = await Http.GetStringAsync($"https://games.roblox.com/v1/games?universeIds={uid}");
                using var gDoc = JsonDocument.Parse(gJson);
                if (gDoc.RootElement.TryGetProperty("data", out var arr) && arr.GetArrayLength() > 0)
                {
                    var el = arr[0];
                    string name = el.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? $"Place {placeId}") : $"Place {placeId}";
                    long playing = el.TryGetProperty("playing", out var pEl) ? pEl.GetInt64() : 0;
                    return (uid, name, playing);
                }
            }
            return (uid, $"Place {placeId}", 0);
        }
        catch { return (0, $"Place {placeId}", 0); }
    }

    private static bool TryExtractPlaceId(string input, out long placeId)
    {
        placeId = 0;
        if (string.IsNullOrWhiteSpace(input)) return false;
        string trimmed = input.Trim();
        if (long.TryParse(trimmed, out long direct) && direct > 0)
        {
            placeId = direct;
            return true;
        }
        var urlMatch = Regex.Match(trimmed, @"roblox\.com/games/(\d+)", RegexOptions.IgnoreCase);
        if (urlMatch.Success && long.TryParse(urlMatch.Groups[1].Value, out long fromUrl) && fromUrl > 0)
        {
            placeId = fromUrl;
            return true;
        }
        return false;
    }

    private async Task SearchByKeywordOrPlaceAsync(bool append = false)
    {
        string q = append ? _activeSearchQuery : GameSearchBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(q))
        {
            if (SortCombo.SelectedItem is string sortId)
                await LoadExploreGamesAsync(sortId, append: false);
            return;
        }

        if (TryExtractPlaceId(q, out long directPid))
        {
            GamesStatusLbl.Text = $"Looking up Place ID {directPid}...";
            LoadMoreGamesBtn.Visibility = Visibility.Collapsed;
            var (uid, title, playing) = await FetchPlaceDetailsAsync(directPid);
            var entry = new RobloxGameEntry { PlaceId = directPid, UniverseId = uid, Name = title, PlayerCount = playing };
            await PopulateGameIconsAsync(new List<RobloxGameEntry> { entry });
            _loadedGames.Clear();
            _loadedGames.Add(entry);
            _nextPageToken = null;
            _isExploreMode = false;
            RenderGamesGrid(null);
            GamesStatusLbl.Text = uid > 0 ? $"Found Place ID {directPid}: {title}" : $"Place ID {directPid} (metadata unavailable)";
            return;
        }

        try
        {
            if (!append)
            {
                _sessionId = Guid.NewGuid().ToString();
                _nextPageToken = null;
                _activeSearchQuery = q;
                _isExploreMode = false;
                _loadedGames.Clear();
                GamesStatusLbl.Text = $"Searching Roblox for '{q}'...";
                LoadMoreGamesBtn.Visibility = Visibility.Collapsed;
            }

            string url = $"https://apis.roblox.com/search-api/omni-search?searchQuery={Uri.EscapeDataString(q)}&pageType=all&sessionId={_sessionId}";
            if (append && !string.IsNullOrEmpty(_nextPageToken))
                url += $"&pageToken={Uri.EscapeDataString(_nextPageToken)}";

            string json = await Http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);

            _nextPageToken = doc.RootElement.TryGetProperty("nextPageToken", out var pt) && pt.ValueKind == JsonValueKind.String
                ? pt.GetString()
                : null;

            var newlyAdded = new List<RobloxGameEntry>();
            if (doc.RootElement.TryGetProperty("searchResults", out var resArr))
            {
                foreach (var group in resArr.EnumerateArray())
                {
                    if (!group.TryGetProperty("contents", out var contents)) continue;
                    foreach (var g in contents.EnumerateArray())
                    {
                        long pid = g.TryGetProperty("rootPlaceId", out var rp) ? rp.GetInt64() : 0;
                        long uid = g.TryGetProperty("universeId", out var uv) ? uv.GetInt64() : 0;
                        string name = g.TryGetProperty("name", out var nm) ? (nm.GetString() ?? "Game") : "Game";
                        long pc = g.TryGetProperty("playerCount", out var pl) ? pl.GetInt64() : 0;
                        if (pid > 0 && !_loadedGames.Any(x => x.PlaceId == pid))
                        {
                            var entry = new RobloxGameEntry { PlaceId = pid, UniverseId = uid, Name = name, PlayerCount = pc };
                            _loadedGames.Add(entry);
                            newlyAdded.Add(entry);
                        }
                    }
                }
            }

            await PopulateGameIconsAsync(newlyAdded);
            RenderGamesGrid(null);
            GamesStatusLbl.Text = _loadedGames.Count > 0
                ? $"Found {_loadedGames.Count} game(s) for '{q}'"
                : $"No games found for '{q}'";
            LoadMoreGamesBtn.Visibility = !string.IsNullOrEmpty(_nextPageToken) && _loadedGames.Count > 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            GamesStatusLbl.Text = "Search error: " + ex.Message;
        }
    }

    private void LoadMoreGames_Click(object s, RoutedEventArgs e)
    {
        if (_isExploreMode)
        {
            if (SortCombo.SelectedItem is string sortId)
                _ = LoadExploreGamesAsync(sortId, append: true);
        }
        else
        {
            _ = SearchByKeywordOrPlaceAsync(append: true);
        }
    }

    private void SortCombo_SelectionChanged(object s, SelectionChangedEventArgs e)
    {
        if (SortCombo.SelectedItem is string sortId)
        {
            GameSearchBox.Text = string.Empty;
            _ = LoadExploreGamesAsync(sortId, append: false);
        }
    }

    private void GameSearchBox_KeyDown(object s, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) _ = SearchByKeywordOrPlaceAsync();
    }

    private void SearchGames_Click(object s, RoutedEventArgs e) => _ = SearchByKeywordOrPlaceAsync();

    private async void FavoriteCurrent_Click(object s, RoutedEventArgs e)
    {
        long pid = _currentPlaceId;
        if (pid <= 0 && long.TryParse(ServersPlaceIdBox.Text.Trim(), out long boxPid))
            pid = boxPid;
        if (pid <= 0) return;

        var (uid, title, _) = await FetchPlaceDetailsAsync(pid);
        AddFavoritePlace(pid, title, uid);
    }

    private void ListViewChk_Changed(object s, RoutedEventArgs e)
    {
        bool list = ListViewChk.IsChecked == true;
        FavListGrid.Visibility = list ? Visibility.Visible : Visibility.Collapsed;
        FavGridPanel.Visibility = list ? Visibility.Collapsed : Visibility.Visible;
    }

    private void FavRowSelect_Click(object s, RoutedEventArgs e)
    {
        if (s is FrameworkElement fe && fe.DataContext is SavedPlaceEntry p)
            PlaceSelected?.Invoke(p.PlaceId, "", false);
    }

    private void FavRowJoin_Click(object s, RoutedEventArgs e)
    {
        if (s is FrameworkElement fe && fe.DataContext is SavedPlaceEntry p)
            PlaceSelected?.Invoke(p.PlaceId, "", true);
    }

    private void FavRowRemove_Click(object s, RoutedEventArgs e)
    {
        if (s is FrameworkElement fe && fe.DataContext is SavedPlaceEntry p)
        {
            _configStore.Config.SavedPlaces.RemoveAll(x => x.PlaceId == p.PlaceId);
            _configStore.Save();
            RefreshFavoritesUi();
        }
    }

    private async Task LoadServersAsync(long placeId)
    {
        ServersStatusLbl.Text = "Loading servers...";
        try
        {
            string json = await Http.GetStringAsync($"https://games.roblox.com/v1/games/{placeId}/servers/Public?sortOrder=Asc&limit=25");
            using var doc = JsonDocument.Parse(json);
            var list = new List<PublicServerEntry>();
            if (doc.RootElement.TryGetProperty("data", out var arr))
            {
                foreach (var el in arr.EnumerateArray())
                {
                    list.Add(new PublicServerEntry
                    {
                        Id = el.TryGetProperty("id", out var idEl) ? (idEl.GetString() ?? "") : "",
                        Playing = el.TryGetProperty("playing", out var pl) ? pl.GetInt32() : 0,
                        MaxPlayers = el.TryGetProperty("maxPlayers", out var mp) ? mp.GetInt32() : 0,
                        Ping = el.TryGetProperty("ping", out var pg) ? pg.GetInt32() : 0,
                        Fps = el.TryGetProperty("fps", out var fp) ? fp.GetDouble() : 0
                    });
                }
            }
            ServersGrid.ItemsSource = list;
            ServersStatusLbl.Text = $"{list.Count} public server(s) loaded";
        }
        catch (Exception ex)
        {
            ServersStatusLbl.Text = "Error: " + ex.Message;
        }
    }

    private void LoadServers_Click(object s, RoutedEventArgs e)
    {
        if (long.TryParse(ServersPlaceIdBox.Text.Trim(), out long pid) && pid > 0)
            _ = LoadServersAsync(pid);
    }

    private void ServerInsert_Click(object s, RoutedEventArgs e)
    {
        if (s is FrameworkElement fe && fe.DataContext is PublicServerEntry srv &&
            long.TryParse(ServersPlaceIdBox.Text.Trim(), out long pid) && pid > 0)
        {
            PlaceSelected?.Invoke(pid, srv.Id, false);
        }
    }

    private void ServerJoin_Click(object s, RoutedEventArgs e)
    {
        if (s is FrameworkElement fe && fe.DataContext is PublicServerEntry srv &&
            long.TryParse(ServersPlaceIdBox.Text.Trim(), out long pid) && pid > 0)
        {
            PlaceSelected?.Invoke(pid, srv.Id, true);
        }
    }
}
