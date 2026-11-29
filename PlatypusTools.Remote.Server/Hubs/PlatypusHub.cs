using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using PlatypusTools.Core.Models.Remote;
using PlatypusTools.Remote.Server.Models;
using PlatypusTools.Remote.Server.Services;

namespace PlatypusTools.Remote.Server.Hubs;

/// <summary>
/// SignalR hub for real-time audio player updates.
/// All connections require authentication via Entra ID.
/// </summary>
[Authorize]
public class PlatypusHub : Hub
{
    private readonly IRemoteAudioService _audioService;
    private readonly ISessionManager _sessionManager;
    private readonly IVaultServiceFactory _vaultServiceFactory;
    private readonly ILogger<PlatypusHub> _logger;

    public PlatypusHub(
        IRemoteAudioService audioService,
        ISessionManager sessionManager,
        IVaultServiceFactory vaultServiceFactory,
        ILogger<PlatypusHub> logger)
    {
        _audioService = audioService;
        _sessionManager = sessionManager;
        _vaultServiceFactory = vaultServiceFactory;
        _logger = logger;
    }

    public override async Task OnConnectedAsync()
    {
        var userId = Context.User?.FindFirst("oid")?.Value 
                  ?? Context.User?.FindFirst("sub")?.Value 
                  ?? "anonymous";
        var userEmail = Context.User?.FindFirst("preferred_username")?.Value 
                     ?? Context.User?.FindFirst("email")?.Value 
                     ?? "unknown";

        _logger.LogInformation("Client connected: {ConnectionId} User: {UserEmail}", 
            Context.ConnectionId, userEmail);

        // Register session
        await _sessionManager.RegisterSessionAsync(userId, new SessionInfo
        {
            SessionId = Context.ConnectionId,
            UserEmail = userEmail,
            ConnectedAt = DateTime.UtcNow,
            LastActivity = DateTime.UtcNow,
            UserAgent = Context.GetHttpContext()?.Request.Headers["User-Agent"].ToString() ?? "Unknown"
        });

        // Send current state to new client
        var nowPlaying = await _audioService.GetNowPlayingAsync();
        await Clients.Caller.SendAsync("NowPlayingUpdated", nowPlaying);

        var queue = await _audioService.GetQueueAsync();
        await Clients.Caller.SendAsync("QueueUpdated", queue);

        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var userId = Context.User?.FindFirst("oid")?.Value 
                  ?? Context.User?.FindFirst("sub")?.Value;

        if (!string.IsNullOrEmpty(userId))
        {
            await _sessionManager.EndSessionAsync(userId, Context.ConnectionId);
        }

        _logger.LogInformation("Client disconnected: {ConnectionId}", Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }

    /// <summary>
    /// Play current track
    /// </summary>
    public async Task Play()
    {
        await _audioService.PlayAsync();
        await BroadcastNowPlaying();
    }

    /// <summary>
    /// Pause playback
    /// </summary>
    public async Task Pause()
    {
        await _audioService.PauseAsync();
        await BroadcastNowPlaying();
    }

    /// <summary>
    /// Stop playback
    /// </summary>
    public async Task Stop()
    {
        await _audioService.StopAsync();
        await BroadcastNowPlaying();
    }

    /// <summary>
    /// Skip to next track
    /// </summary>
    public async Task NextTrack()
    {
        await _audioService.NextTrackAsync();
        await BroadcastNowPlaying();
        await BroadcastQueue();
    }

    /// <summary>
    /// Go to previous track
    /// </summary>
    public async Task PreviousTrack()
    {
        await _audioService.PreviousTrackAsync();
        await BroadcastNowPlaying();
        await BroadcastQueue();
    }

    /// <summary>
    /// Seek to position (0.0 - 1.0)
    /// </summary>
    public async Task Seek(double position)
    {
        await _audioService.SeekAsync(position);
        await BroadcastNowPlaying();
    }

    /// <summary>
    /// Set volume (0.0 - 1.0)
    /// </summary>
    public async Task SetVolume(double volume)
    {
        await _audioService.SetVolumeAsync(volume);
        await BroadcastNowPlaying();
    }

    /// <summary>
    /// Clear the queue
    /// </summary>
    public async Task ClearQueue()
    {
        await _audioService.ClearQueueAsync();
        await BroadcastQueue();
    }

    /// <summary>
    /// Shuffle the queue
    /// </summary>
    public async Task ShuffleQueue()
    {
        await _audioService.ShuffleQueueAsync();
        await BroadcastQueue();
    }

    /// <summary>
    /// Remove item from queue by index
    /// </summary>
    public async Task RemoveFromQueue(int index)
    {
        await _audioService.RemoveFromQueueAsync(index);
        await BroadcastQueue();
    }

    /// <summary>
    /// Play specific queue item
    /// </summary>
    public async Task PlayQueueItem(int index)
    {
        await _audioService.PlayQueueItemAsync(index);
        await BroadcastNowPlaying();
        await BroadcastQueue();
    }

    /// <summary>
    /// Add file to queue
    /// </summary>
    public async Task AddToQueue(string path)
    {
        await _audioService.AddToQueueAsync(path);
        await BroadcastQueue();
    }

    /// <summary>
    /// Get library folders (music library roots)
    /// </summary>
    public async Task<IReadOnlyList<LibraryFolderDto>> GetLibraryFolders()
    {
        return await _audioService.GetLibraryFoldersAsync();
    }

    /// <summary>
    /// Get files and subfolders in a library path
    /// </summary>
    public async Task<IReadOnlyList<LibraryFileDto>> GetLibraryFiles(string path)
    {
        return await _audioService.GetLibraryFilesAsync(path);
    }

    /// <summary>
    /// Add file to queue and play it immediately
    /// </summary>
    public async Task PlayFile(string path)
    {
        await _audioService.AddToQueueAsync(path);
        var queue = await _audioService.GetQueueAsync();
        // Play the last item (the one we just added)
        if (queue.Count > 0)
        {
            await _audioService.PlayQueueItemAsync(queue.Count - 1);
        }
        await BroadcastNowPlaying();
        await BroadcastQueue();
    }

    // ========== Vault Hub Methods ==========

    /// <summary>
    /// Get vault status (exists, unlocked, item counts)
    /// </summary>
    public VaultStatusDto GetVaultStatus()
    {
        return UseVault(service => service.GetStatus(), requireUnlocked: false);
    }

    /// <summary>
    /// Unlock vault with master password
    /// </summary>
    public VaultStatusDto UnlockVault(string masterPassword)
    {
        var service = GetVaultService();
        if (!service.Unlock(masterPassword))
        {
            _logger.LogWarning("Failed vault unlock attempt from {ConnectionId}", Context.ConnectionId);
            throw new HubException("Vault unlock failed.");
        }
        _logger.LogInformation("Vault unlocked by {ConnectionId}", Context.ConnectionId);
        return service.GetStatus();
    }

    /// <summary>
    /// Lock vault
    /// </summary>
    public void LockVault()
    {
        GetVaultService().Lock();
        _logger.LogInformation("Vault locked by {ConnectionId}", Context.ConnectionId);
    }

    /// <summary>
    /// Get vault items with optional filtering
    /// </summary>
    public List<VaultItemDto>? GetVaultItems(string? filter, int? type, string? folderId)
    {
        return UseVault(service => service.GetItems(filter, type, folderId));
    }

    /// <summary>
    /// Get a single vault item by ID
    /// </summary>
    public VaultItemDto? GetVaultItem(string id)
    {
        return UseVault(service => service.GetItem(id));
    }

    /// <summary>
    /// Add a new vault item
    /// </summary>
    public VaultItemDto? AddVaultItem(AddVaultItemRequest request)
    {
        return UseVault(service => service.AddItem(request));
    }

    /// <summary>
    /// Delete a vault item by ID
    /// </summary>
    public bool DeleteVaultItem(string id)
    {
        return UseVault(service => service.DeleteItem(id));
    }

    /// <summary>
    /// Get vault folders
    /// </summary>
    public List<VaultFolderDto>? GetVaultFolders()
    {
        return UseVault(service => service.GetFolders());
    }

    /// <summary>
    /// Get authenticator entries with live TOTP codes
    /// </summary>
    public List<AuthenticatorEntryDto>? GetAuthenticatorEntries()
    {
        return UseVault(service => service.GetAuthenticatorEntries());
    }

    /// <summary>
    /// Add authenticator entry from otpauth URI or manual entry
    /// </summary>
    public AuthenticatorEntryDto? AddAuthenticatorEntry(AddAuthenticatorRequest request)
    {
        return UseVault(service => service.AddAuthenticatorEntry(request));
    }

    /// <summary>
    /// Delete an authenticator entry
    /// </summary>
    public bool DeleteAuthenticatorEntry(string id)
    {
        return UseVault(service => service.DeleteAuthenticatorEntry(id));
    }

    /// <summary>
    /// Generate a random password
    /// </summary>
    public string GeneratePassword(GeneratePasswordRequest request)
    {
        return UseVault(service => service.GeneratePassword(request), requireUnlocked: false);
    }

    private IVaultService GetVaultService()
    {
        return _vaultServiceFactory.ForPrincipal(Context.User)
            ?? throw new HubException("Authenticated identity is missing issuer, tenant, or user ID claims.");
    }

    private T UseVault<T>(Func<IVaultService, T> operation, bool requireUnlocked = true)
    {
        var service = GetVaultService();
        if (requireUnlocked && !service.IsUnlocked)
            throw new HubException("Vault is locked for this authenticated identity.");

        try
        {
            return operation(service);
        }
        catch (VaultWriteConflictException ex)
        {
            throw new HubException(ex.Message);
        }
        catch (VaultLockedException)
        {
            throw new HubException("Vault is locked for this authenticated identity.");
        }
    }

    private async Task BroadcastNowPlaying()
    {
        var nowPlaying = await _audioService.GetNowPlayingAsync();
        await Clients.All.SendAsync("NowPlayingUpdated", nowPlaying);
    }

    private async Task BroadcastQueue()
    {
        var queue = await _audioService.GetQueueAsync();
        await Clients.All.SendAsync("QueueUpdated", queue);
    }
}
