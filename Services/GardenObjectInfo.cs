using System.Numerics;

namespace GardenMinimal.Services;

/// <summary>
/// Plain-data snapshot of one housing object, safe to use outside unsafe code.
/// FurnitureIndex is the slot in the territory's FurnitureMemory, or -1 when it could not be read.
/// </summary>
public readonly record struct GardenObjectInfo(
    int ArrayIndex,
    byte ObjectKind,
    uint BaseId,
    uint EntityId,
    Vector3 Position,
    string Name,
    int FurnitureIndex,
    byte EventState,
    uint GimmickId,
    int EntryId,
    byte HousingType,
    float Rotation = 0f);
