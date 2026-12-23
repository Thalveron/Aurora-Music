using System;
using System.Collections.Generic;
using System.Text.Json;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Together;

public sealed class TogetherRolePermissionsDto
{
    public bool ControlPlayback { get; set; }
    public bool SkipTrack { get; set; }
    public bool AddOwnTracks { get; set; }
    public bool ManageQueue { get; set; }
    public bool SwitchRadio { get; set; }
    public bool ChatReaction { get; set; }
    public bool ShareInvite { get; set; }

    public static TogetherRolePermissionsDto From(JsonElement el) => new()
    {
        ControlPlayback = JsonHelpers.Bool(el, "controlPlayback"),
        SkipTrack = JsonHelpers.Bool(el, "skipTrack"),
        AddOwnTracks = JsonHelpers.Bool(el, "addOwnTracks"),
        ManageQueue = JsonHelpers.Bool(el, "manageQueue"),
        SwitchRadio = JsonHelpers.Bool(el, "switchRadio"),
        ChatReaction = JsonHelpers.Bool(el, "chatReaction"),
        ShareInvite = JsonHelpers.Bool(el, "shareInvite"),
    };

    public Dictionary<string, object?> ToMap() => new()
    {
        ["controlPlayback"] = ControlPlayback,
        ["skipTrack"] = SkipTrack,
        ["addOwnTracks"] = AddOwnTracks,
        ["manageQueue"] = ManageQueue,
        ["switchRadio"] = SwitchRadio,
        ["chatReaction"] = ChatReaction,
        ["shareInvite"] = ShareInvite,
    };

    public TogetherRolePermissionsDto Clone() => new()
    {
        ControlPlayback = ControlPlayback,
        SkipTrack = SkipTrack,
        AddOwnTracks = AddOwnTracks,
        ManageQueue = ManageQueue,
        SwitchRadio = SwitchRadio,
        ChatReaction = ChatReaction,
        ShareInvite = ShareInvite,
    };
}

public sealed class TogetherPermissionsDto
{
    public string Preset { get; init; } = "radio";
    public TogetherRolePermissionsDto Member { get; init; } = new();
    public TogetherRolePermissionsDto Guest { get; init; } = new();

    public static TogetherPermissionsDto From(JsonElement el) => new()
    {
        Preset = JsonHelpers.Text(el, "preset"),
        Member = el.TryGetProperty("member", out var m) && m.ValueKind == JsonValueKind.Object
            ? TogetherRolePermissionsDto.From(m)
            : new TogetherRolePermissionsDto(),
        Guest = el.TryGetProperty("guest", out var g) && g.ValueKind == JsonValueKind.Object
            ? TogetherRolePermissionsDto.From(g)
            : new TogetherRolePermissionsDto(),
    };
}

public sealed class TogetherTrackDto
{
    public string Id { get; init; } = "";
    public string SourceType { get; init; } = "";
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public long DurationMs { get; init; }
    public string SubsonicId { get; init; } = "";
    public string CoverArtId { get; init; } = "";
    public string PublicStreamUrl { get; init; } = "";
    public string AddedByMemberId { get; init; } = "";
    public string AddedByName { get; init; } = "";
    public string GuestStreamUrl { get; init; } = "";
    public string GuestCoverUrl { get; init; } = "";
    public string GuestLyricsUrl { get; init; } = "";

    public static TogetherTrackDto From(JsonElement el) => new()
    {
        Id = JsonHelpers.Text(el, "id"),
        SourceType = JsonHelpers.Text(el, "sourceType"),
        Title = JsonHelpers.Text(el, "title"),
        Artist = JsonHelpers.Text(el, "artist"),
        Album = JsonHelpers.Text(el, "album"),
        DurationMs = JsonHelpers.Long(el, "durationMs"),
        SubsonicId = JsonHelpers.Text(el, "subsonicId"),
        CoverArtId = JsonHelpers.Text(el, "coverArtId"),
        PublicStreamUrl = JsonHelpers.Text(el, "publicStreamUrl"),
        AddedByMemberId = JsonHelpers.Text(el, "addedByMemberId"),
        AddedByName = JsonHelpers.Text(el, "addedByName"),
        GuestStreamUrl = JsonHelpers.Text(el, "guestStreamUrl"),
        GuestCoverUrl = JsonHelpers.Text(el, "guestCoverUrl"),
        GuestLyricsUrl = JsonHelpers.Text(el, "guestLyricsUrl"),
    };
}

public sealed class TogetherPlaybackDto
{
    public bool Playing { get; init; }
    public long PositionMs { get; init; }
    public long UpdatedAtMs { get; init; }
    public long ServerNowMs { get; init; }
    public long TrackGeneration { get; init; }
    public int CurrentIndex { get; init; } = -1;
    public TogetherTrackDto? CurrentTrack { get; init; }

    public static TogetherPlaybackDto From(JsonElement el) => new()
    {
        Playing = JsonHelpers.Bool(el, "playing"),
        PositionMs = JsonHelpers.Long(el, "positionMs"),
        UpdatedAtMs = JsonHelpers.Long(el, "updatedAtMs"),
        ServerNowMs = JsonHelpers.Long(el, "serverNowMs"),
        TrackGeneration = JsonHelpers.Long(el, "trackGeneration"),
        CurrentIndex = JsonHelpers.Int(el, "currentIndex"),
        CurrentTrack = el.TryGetProperty("currentTrack", out var ct) && ct.ValueKind == JsonValueKind.Object
            ? TogetherTrackDto.From(ct)
            : null,
    };
}

public sealed class TogetherMemberDto
{
    public string Id { get; init; } = "";
    public string Nickname { get; init; } = "";
    public string Role { get; init; } = "guest"; // host | member | guest
    public string Network { get; init; } = "public"; // lan | public
    public bool Online { get; init; }
    public long JoinedAtMs { get; init; }

    public static TogetherMemberDto From(JsonElement el) => new()
    {
        Id = JsonHelpers.Text(el, "id"),
        Nickname = JsonHelpers.Text(el, "nickname"),
        Role = JsonHelpers.Text(el, "role"),
        Network = JsonHelpers.Text(el, "network"),
        Online = JsonHelpers.Bool(el, "online"),
        JoinedAtMs = JsonHelpers.Long(el, "joinedAtMs"),
    };
}

public sealed class TogetherInviteDto
{
    public string InviteCode { get; init; } = "";
    public string InviteToken { get; init; } = "";
    public string InviteUrl { get; init; } = "";
    public long Epoch { get; init; }

    public static TogetherInviteDto From(JsonElement el) => new()
    {
        InviteCode = JsonHelpers.Text(el, "inviteCode"),
        InviteToken = JsonHelpers.Text(el, "inviteToken"),
        InviteUrl = JsonHelpers.Text(el, "inviteUrl"),
        Epoch = JsonHelpers.Long(el, "epoch"),
    };
}

public sealed class TogetherReactionDto
{
    public string FromName { get; init; } = "";
    public string FromRole { get; init; } = "";
    public string Text { get; init; } = "";
    public long ServerNowMs { get; init; }

    public static TogetherReactionDto From(JsonElement el) => new()
    {
        FromName = JsonHelpers.Text(el, "fromName"),
        FromRole = JsonHelpers.Text(el, "fromRole"),
        Text = JsonHelpers.Text(el, "text"),
        ServerNowMs = JsonHelpers.Long(el, "serverNowMs"),
    };
}

public sealed class TogetherDiscoveredLanRoomDto
{
    public string RoomId { get; init; } = "";
    public string Name { get; init; } = "";
    public string HostName { get; init; } = "";
    public string Host { get; init; } = "";
    public int Port { get; init; }
    public string Address { get; init; } = "";
    public int MemberCount { get; init; } = 1;
    public int MaxMembers { get; init; } = 8;
    public string Preset { get; init; } = "radio";

    public static TogetherDiscoveredLanRoomDto From(JsonElement el) => new()
    {
        RoomId = JsonHelpers.Text(el, "roomId"),
        Name = JsonHelpers.Text(el, "name"),
        HostName = JsonHelpers.Text(el, "hostName"),
        Host = JsonHelpers.Text(el, "host"),
        Port = JsonHelpers.Int(el, "port"),
        Address = JsonHelpers.Text(el, "address"),
        MemberCount = JsonHelpers.Int(el, "memberCount"),
        MaxMembers = JsonHelpers.Int(el, "maxMembers"),
        Preset = JsonHelpers.Text(el, "preset"),
    };
}

public sealed class TogetherRoomSnapshotDto
{
    public string RoomId { get; init; } = "";
    public string Name { get; init; } = "";
    public string Mode { get; init; } = ""; // lan | public
    public string LanAddress { get; init; } = "";
    public string HostMemberId { get; init; } = "";
    public int MaxMembers { get; init; } = 8;
    public string TtlMode { get; init; } = "dissolve";
    public long ExpiresAtMs { get; init; }
    public TogetherPermissionsDto Permissions { get; init; } = new();
    public TogetherPlaybackDto Playback { get; init; } = new();
    public IReadOnlyList<TogetherTrackDto> Queue { get; init; } = Array.Empty<TogetherTrackDto>();
    public IReadOnlyList<TogetherMemberDto> Members { get; init; } = Array.Empty<TogetherMemberDto>();
    public TogetherMemberDto Self { get; init; } = new();
    public TogetherInviteDto? Invite { get; init; }
    public long ServerNowMs { get; init; }

    public bool IsHost => string.Equals(Self.Role, "host", StringComparison.OrdinalIgnoreCase);
    public bool IsGuest => string.Equals(Self.Role, "guest", StringComparison.OrdinalIgnoreCase);
    public bool IsMember => string.Equals(Self.Role, "member", StringComparison.OrdinalIgnoreCase);

    public bool CanControlPlayback => IsHost || (IsGuest ? Permissions.Guest.ControlPlayback : Permissions.Member.ControlPlayback);
    public bool CanSkipTrack => IsHost || (IsGuest ? Permissions.Guest.SkipTrack : Permissions.Member.SkipTrack);
    public bool CanAddOwnTracks => !IsGuest && (IsHost || Permissions.Member.AddOwnTracks);
    public bool CanManageQueue => !IsGuest && (IsHost || Permissions.Member.ManageQueue);
    public bool CanSwitchRadio => !IsGuest && (IsHost || Permissions.Member.SwitchRadio);
    public bool CanChatReaction => IsHost || (IsGuest ? Permissions.Guest.ChatReaction : Permissions.Member.ChatReaction);
    public bool CanShareInvite => IsHost || (IsGuest ? Permissions.Guest.ShareInvite : Permissions.Member.ShareInvite);

    public static TogetherRoomSnapshotDto From(JsonElement el)
    {
        var queue = new List<TogetherTrackDto>();
        if (el.TryGetProperty("queue", out var qa) && qa.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in qa.EnumerateArray())
                queue.Add(TogetherTrackDto.From(item));
        }
        var members = new List<TogetherMemberDto>();
        if (el.TryGetProperty("members", out var ma) && ma.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in ma.EnumerateArray())
                members.Add(TogetherMemberDto.From(item));
        }
        return new TogetherRoomSnapshotDto
        {
            RoomId = JsonHelpers.Text(el, "roomId"),
            Name = JsonHelpers.Text(el, "name"),
            Mode = JsonHelpers.Text(el, "mode"),
            LanAddress = JsonHelpers.Text(el, "lanAddress"),
            HostMemberId = JsonHelpers.Text(el, "hostMemberId"),
            MaxMembers = JsonHelpers.Int(el, "maxMembers"),
            TtlMode = JsonHelpers.Text(el, "ttlMode"),
            ExpiresAtMs = JsonHelpers.Long(el, "expiresAtMs"),
            Permissions = el.TryGetProperty("permissions", out var perms) && perms.ValueKind == JsonValueKind.Object
                ? TogetherPermissionsDto.From(perms)
                : new TogetherPermissionsDto(),
            Playback = el.TryGetProperty("playback", out var pb) && pb.ValueKind == JsonValueKind.Object
                ? TogetherPlaybackDto.From(pb)
                : new TogetherPlaybackDto(),
            Queue = queue,
            Members = members,
            Self = el.TryGetProperty("self", out var self) && self.ValueKind == JsonValueKind.Object
                ? TogetherMemberDto.From(self)
                : new TogetherMemberDto(),
            Invite = el.TryGetProperty("invite", out var inv) && inv.ValueKind == JsonValueKind.Object
                ? TogetherInviteDto.From(inv)
                : null,
            ServerNowMs = JsonHelpers.Long(el, "serverNowMs"),
        };
    }
}

public sealed class TogetherPayload
{
    public bool InRoom { get; init; }
    public string RoomMode { get; init; } = ""; // "" | lan | public
    public string ServerUrl { get; init; } = "";
    public string ActiveServerUrl { get; init; } = "";
    public string LocalLanAddress { get; init; } = "";
    public string ActiveLanAddress { get; init; } = "";
    public bool Discovering { get; init; }
    public IReadOnlyList<TogetherDiscoveredLanRoomDto> DiscoveredLanRooms { get; init; } = Array.Empty<TogetherDiscoveredLanRoomDto>();
    public bool LoggedIn { get; init; }
    public string ServerUsername { get; init; } = "";
    public string SyncStatus { get; init; } = "idle";
    public long RttMs { get; init; } = -1;
    public string Status { get; init; } = "";
    public string Error { get; init; } = "";
    public bool Busy { get; init; }
    public TogetherRoomSnapshotDto? Room { get; init; }
    public IReadOnlyList<TogetherReactionDto> Reactions { get; init; } = Array.Empty<TogetherReactionDto>();

    public static TogetherPayload From(JsonElement root)
    {
        var reactions = new List<TogetherReactionDto>();
        if (root.TryGetProperty("reactions", out var ra) && ra.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in ra.EnumerateArray())
                reactions.Add(TogetherReactionDto.From(item));
        }
        var discovered = new List<TogetherDiscoveredLanRoomDto>();
        if (root.TryGetProperty("discoveredLanRooms", out var da) && da.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in da.EnumerateArray())
                discovered.Add(TogetherDiscoveredLanRoomDto.From(item));
        }
        TogetherRoomSnapshotDto? room = null;
        if (root.TryGetProperty("room", out var r) && r.ValueKind == JsonValueKind.Object)
        {
            room = TogetherRoomSnapshotDto.From(r);
        }
        return new TogetherPayload
        {
            InRoom = JsonHelpers.Bool(root, "inRoom") && room is not null,
            RoomMode = JsonHelpers.Text(root, "roomMode"),
            ServerUrl = JsonHelpers.Text(root, "serverUrl"),
            ActiveServerUrl = JsonHelpers.Text(root, "activeServerUrl"),
            LocalLanAddress = JsonHelpers.Text(root, "localLanAddress"),
            ActiveLanAddress = JsonHelpers.Text(root, "activeLanAddress"),
            Discovering = JsonHelpers.Bool(root, "discovering"),
            DiscoveredLanRooms = discovered,
            LoggedIn = JsonHelpers.Bool(root, "loggedIn"),
            ServerUsername = JsonHelpers.Text(root, "serverUsername"),
            SyncStatus = JsonHelpers.Text(root, "syncStatus"),
            RttMs = JsonHelpers.Long(root, "rttMs"),
            Status = JsonHelpers.Text(root, "status"),
            Error = JsonHelpers.Text(root, "error"),
            Busy = JsonHelpers.Bool(root, "busy"),
            Room = room,
            Reactions = reactions,
        };
    }
}

public sealed class TogetherServerTestResult
{
    public bool Ok { get; init; }
    public long RttMs { get; init; }
    public long ServerNowMs { get; init; }
    public string Error { get; init; } = "";

    public static TogetherServerTestResult From(JsonElement root) => new()
    {
        Ok = JsonHelpers.Bool(root, "ok"),
        RttMs = JsonHelpers.Long(root, "rttMs"),
        ServerNowMs = JsonHelpers.Long(root, "serverNowMs"),
        Error = JsonHelpers.Text(root, "error"),
    };
}

public sealed class TogetherTrackPickDto
{
    public string Key { get; init; } = "";
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public long DurationMs { get; init; }
    public string CoverId { get; init; } = "";

    public static TogetherTrackPickDto From(JsonElement el) => new()
    {
        Key = JsonHelpers.Text(el, "key"),
        Id = JsonHelpers.Text(el, "id"),
        Title = JsonHelpers.Text(el, "title"),
        Artist = JsonHelpers.Text(el, "artist"),
        Album = JsonHelpers.Text(el, "album"),
        DurationMs = JsonHelpers.Long(el, "durationMs"),
        CoverId = JsonHelpers.Text(el, "coverId"),
    };
}

public sealed class TogetherRadioOptionDto
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public string StreamUrl { get; init; } = "";
    public string CoverId { get; init; } = "";

    public static TogetherRadioOptionDto From(JsonElement el) => new()
    {
        Id = JsonHelpers.Text(el, "id"),
        Title = JsonHelpers.Text(el, "title"),
        Subtitle = JsonHelpers.Text(el, "subtitle"),
        StreamUrl = JsonHelpers.Text(el, "streamUrl"),
        CoverId = JsonHelpers.Text(el, "coverId"),
    };
}

internal static class JsonHelpers
{
    public static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    public static bool Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    public static int Int(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : 0;

    public static long Long(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.TryGetInt64(out var number) ? number : 0;
}
