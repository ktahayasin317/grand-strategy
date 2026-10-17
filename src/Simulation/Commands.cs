namespace GrandStrategy.Simulation;

/// <summary>
/// A player/AI intent. UI and AI never mutate simulation state directly: they submit commands
/// that the simulation validates (spec §7: data -> systems -> UI, one direction only).
/// </summary>
public interface ICommand
{
    string Name { get; }
}

public readonly record struct CommandResult(bool Success, string? Error)
{
    public static CommandResult Ok() => new(true, null);
    public static CommandResult Fail(string error) => new(false, error);
}

public sealed record SetProvinceOwnerCommand(int ProvinceId, int CountryIndex) : ICommand
{
    public string Name => "set_province_owner";
}

public sealed record SetProvinceControllerCommand(int ProvinceId, int CountryIndex) : ICommand
{
    public string Name => "set_province_controller";
}

/// <summary>Validates and applies commands. The only legal write path into SimulationState.</summary>
public sealed class CommandProcessor
{
    private readonly SimulationState _state;

    public CommandProcessor(SimulationState state) => _state = state;

    public CommandResult Apply(ICommand command) => command switch
    {
        SetProvinceOwnerCommand cmd => ApplyOwner(cmd),
        SetProvinceControllerCommand cmd => ApplyController(cmd),
        _ => CommandResult.Fail($"unknown command {command.Name}"),
    };

    private CommandResult ApplyOwner(SetProvinceOwnerCommand cmd)
    {
        var error = Validate(cmd.ProvinceId, cmd.CountryIndex);
        if (error is not null) return CommandResult.Fail(error);
        _state.SetOwner(cmd.ProvinceId, cmd.CountryIndex);
        return CommandResult.Ok();
    }

    private CommandResult ApplyController(SetProvinceControllerCommand cmd)
    {
        var error = Validate(cmd.ProvinceId, cmd.CountryIndex);
        if (error is not null) return CommandResult.Fail(error);
        _state.SetController(cmd.ProvinceId, cmd.CountryIndex);
        return CommandResult.Ok();
    }

    private string? Validate(int provinceId, int countryIndex)
    {
        if (provinceId <= 0 || provinceId > _state.Map.ProvinceCount)
            return $"province {provinceId} does not exist";
        if (!_state.Map.IsLandProvince(provinceId))
            return $"province {provinceId} is not a land province";
        if (countryIndex < 0 || countryIndex > _state.Map.Countries.Count)
            return $"country index {countryIndex} does not exist";
        return null;
    }
}
