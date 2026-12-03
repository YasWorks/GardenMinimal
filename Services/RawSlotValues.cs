namespace GardenMinimal.Services;

/// <summary>
/// The five raw values the game keeps for one plant slot. <see cref="PlantSlotReader"/> explains what each one means.
/// </summary>
public readonly record struct RawSlotValues(ushort Value1, byte Value2, byte Value3, byte Value4, byte Value5)
{
    public override string ToString() => $"[{Value1},{Value2},{Value3},{Value4},{Value5}]";
}
