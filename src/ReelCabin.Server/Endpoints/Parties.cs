using ReelCabin.Core.Party;
using ReelCabin.Core.Remote;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ReelCabin.Server.Endpoints;

/// <summary>
/// Watching together. Each device takes the seat of its own id, and a room whose file it can't reach is not found, as
/// an unknown id is. A body is read inside its handler, after <see cref="DeviceAuth"/>, as in <see cref="Playback"/>.
/// </summary>
internal static class Parties
{
    public static void Map(IEndpointRouteBuilder api, PartyHub hub)
    {
        api.MapGet("parties", (HttpContext context) => ApiResults.Ok(hub.List(DeviceAuth.Viewer(context).Viewer)));

        api.MapPost("parties", async (HttpContext context) =>
        {
            var who = Guest(context);
            var body = await ApiResults.ReadJson<CreatePartyRequest>(context);
            if (body is not { FileId: { } fileId }) return ApiResults.Error(ApiErrorCode.BadRequest);

            return Reply(hub.Create(who, fileId));
        });

        api.MapGet("parties/{id}", (HttpContext context, string id) => Reply(hub.Get(Guest(context), id)));

        api.MapGet("parties/{id}/details", (HttpContext context, string id, long? activityVersion) =>
            hub.GetDetails(Guest(context), id, activityVersion) is { } details
                ? ApiResults.Ok(details)
                : ApiResults.Error(ApiErrorCode.NotFound));

        api.MapPost("parties/{id}/join", (HttpContext context, string id) => Reply(hub.Join(Guest(context), id)));

        // Leaves room {id} only, so a leave that arrives after a join elsewhere stays there. It answers the same when the
        // device isn't in that room.
        api.MapPost("parties/{id}/leave", (HttpContext context, string id) =>
        {
            hub.Leave(DeviceAuth.Viewer(context).Device.Id, id);
            return Results.NoContent();
        });

        api.MapPost("parties/{id}/command", async (HttpContext context, string id) =>
        {
            var who = Guest(context);
            var body = await ApiResults.ReadJson<PartyCommand>(context);
            if (body is null || !IsWhole(body)) return ApiResults.Error(ApiErrorCode.BadRequest);

            return Reply(hub.Command(who, id, body));
        });

        api.MapPut("parties/{id}/control", async (HttpContext context, string id) =>
        {
            var who = Guest(context);
            var body = await ApiResults.ReadJson<PartyControlRequest>(context);
            if (body is not { Control: { } control }) return ApiResults.Error(ApiErrorCode.BadRequest);

            return Reply(hub.SetControl(who, id, control));
        });

        api.MapPut("parties/{id}/status", async (HttpContext context, string id) =>
        {
            var who = Guest(context);
            var body = await ApiResults.ReadJson<PartyStatus>(context);
            if (body is not { State: not null }) return ApiResults.Error(ApiErrorCode.BadRequest);

            return Reply(hub.Report(who, id, body));
        });

        api.MapGet("parties/{id}/messages", (HttpContext context, string id, long? after) =>
            hub.Messages(Guest(context), id, after ?? 0) is { } lines
                ? ApiResults.Ok(lines)
                : ApiResults.Error(ApiErrorCode.NotFound));

        api.MapPost("parties/{id}/messages", async (HttpContext context, string id) =>
        {
            var who = Guest(context);
            var body = await ApiResults.ReadJson<PartyMessageRequest>(context);
            if (body is not { Text: { } text }) return ApiResults.Error(ApiErrorCode.BadRequest);

            var said = hub.Say(who, id, text);
            return said.Outcome switch
            {
                SayOutcome.Said => ApiResults.Ok(said.Message),
                SayOutcome.BadText => ApiResults.Error(ApiErrorCode.BadRequest),
                SayOutcome.TooFast => ApiResults.Error(ApiErrorCode.Busy),
                _ => ApiResults.Error(ApiErrorCode.NotFound),
            };
        });

        api.MapPut("parties/{id}/members/{targetId:int}", async (HttpContext context, string id, int targetId) =>
        {
            var who = Guest(context);
            var body = await ApiResults.ReadJson<PartyModerationRequest>(context);
            if (body?.Action is not { } action || !Enum.IsDefined(action))
                return ApiResults.Error(ApiErrorCode.BadRequest);

            return Reply(hub.Moderate(who, id, targetId, action));
        });
    }

    private static PartyGuest Guest(HttpContext context)
    {
        var who = DeviceAuth.Viewer(context);
        return new PartyGuest(new PartySeat(who.Device.Id, who.Account.Id, who.Account.Name, who.Device.Name), who.Viewer);
    }

    private static IResult Reply(PartyState? state) => state is null ? ApiResults.Error(ApiErrorCode.NotFound) : ApiResults.Ok(state);

    // What the room needs to act on the kind. A value it refuses, such as a negative position, is its own to answer.
    private static bool IsWhole(PartyCommand command) => command.Kind switch
    {
        null => false,
        PartyCommandKind.Play or PartyCommandKind.Pause => command.Seq is not null,
        PartyCommandKind.Seek => command.Seq is not null && command.PositionS is not null,
        _ => true,
    };
}
