using Keel.Criteria;

namespace Keel.Runtime.Json;

public static partial class CriteriaJson
{
    private const int InSetBit = 131072;

    /// <summary><c>{"inSet":"SetName"}</c> (no other property; the name is checked by the resolver, which answers unknown and hidden alike).</summary>
    private static InSetNode BuildInSet(string path, int seen, string name)
    {
        if (seen != InSetBit) throw new CriteriaFormatException("An object set node allows only 'inSet'.", path);
        if (name.Length is 0 or > InSetNode.MaxNameLength)
            throw new CriteriaFormatException($"'inSet' must be a set name of 1 to {InSetNode.MaxNameLength} characters.", path + ".inSet");
        return new InSetNode(name);
    }
}
