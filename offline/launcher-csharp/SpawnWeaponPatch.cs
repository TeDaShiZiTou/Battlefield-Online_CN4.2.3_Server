using System.Text;

namespace BfoOffline;

// 4.2.3 Soldier::addItem (0x104DC500) allocates the first free slot starting
// at 1, regardless of the weapon template's itemIndex. pickupKit starts at 3.
// The CN descriptor used primary/pistol/knife, making slot 3 the knife.
internal static class SpawnWeaponPatch
{
    internal const int Hook = 0x78D7A, HelperRva = 0x7CE000, HelperLength = 542, OrderOffset = 0x205;
    private const string KnownHelper = "629a0be377ab0511d16600e0b7ee2918b16961a10083c0e511ddc134608b1774";
    internal static readonly byte[] PreviousOrder = [2, 1, 0, 3, 4, 5];
    internal static readonly byte[] Order = [0, 1, 2, 3, 4, 5];

    internal static byte[] Patch(byte[] before)
    {
        var pe = new PeImage(before); int nt = checked((int)pe.Read32(60)), optional = nt + 24;
        if (pe.Read32(optional + 28) != 0x400000) throw new InvalidDataException("unsupported spawn client");
        int table = optional + pe.Read16(nt + 20);
        var headers = Enumerable.Range(0, pe.Read16(nt + 6)).Select(i => table + 40 * i)
            .Where(h => Encoding.ASCII.GetString(before, h, 8).TrimEnd('\0') == ".ofload").ToArray();
        if (headers.Length != 1 || pe.Read32(headers[0] + 12) != HelperRva || pe.Read32(headers[0] + 8) != HelperLength)
            throw new InvalidDataException("unknown custom spawn descriptor allocation");
        byte[] jump = Wire.Join(new byte[] { 0xE9 }, BitConverter.GetBytes(HelperRva - Hook - 5), new byte[] { 0x90, 0x90 });
        if (!before.AsSpan(pe.Offset(Hook, jump.Length), jump.Length).SequenceEqual(jump))
            throw new InvalidDataException("unknown custom spawn descriptor hook");
        byte[] helper = before.Skip(pe.Offset(HelperRva, HelperLength)).Take(HelperLength).ToArray();
        var order = helper.AsSpan(OrderOffset, Order.Length);
        if (!order.SequenceEqual(PreviousOrder) && !order.SequenceEqual(Order))
            throw new InvalidDataException("unknown spawn weapon slot order");
        PreviousOrder.CopyTo(helper, OrderOffset);
        if (Atomic.Hash(helper) != KnownHelper) throw new InvalidDataException("unknown custom spawn descriptor code");
        return NativeFeatures.PatchImage(before, [new(HelperRva + OrderOffset, PreviousOrder, Order)], true);
    }
}
