namespace CivilEngineering.Agents.Tools;

/// <summary>Ready-to-run example inputs.</summary>
public static class ExampleModels
{
    /// <summary>Single-bay steel portal frame (6 m span, 4 m high) with dead, live and earthquake loads and SNI 1727 combinations, in the structural JSON format.</summary>
    public const string PortalFrameJson = """
        {
          // CivilEngineering.Net structural model. All values are SI: m, N, Pa, kg. Z is up.
          "name": "Steel portal frame",
          "materials": [ { "name": "BJ41", "type": "steel", "grade": "BJ 41" } ],
          "sections": [
            { "name": "Column", "catalog": "H 300x300" },
            { "name": "Beam", "catalog": "WF 400x200" }
          ],
          "nodes": [
            { "name": "A", "x": 0, "y": 0, "z": 0, "restraint": "fixed" },
            { "name": "B", "x": 0, "y": 0, "z": 4, "restraint": "010101" },
            { "name": "C", "x": 6, "y": 0, "z": 4, "restraint": "010101" },
            { "name": "D", "x": 6, "y": 0, "z": 0, "restraint": "fixed" }
          ],
          "members": [
            { "name": "C1", "i": "A", "j": "B", "material": "BJ41", "section": "Column" },
            { "name": "B1", "i": "B", "j": "C", "material": "BJ41", "section": "Beam" },
            { "name": "C2", "i": "D", "j": "C", "material": "BJ41", "section": "Column" }
          ],
          "loadCases": [
            { "name": "D", "type": "dead", "selfWeight": 1 },
            { "name": "L", "type": "live" },
            { "name": "EX", "type": "earthquake" }
          ],
          "nodalLoads": [ { "case": "EX", "node": "B", "fx": 40000 } ],
          "memberLoads": [
            { "case": "D", "member": "B1", "kind": "uniform", "w": -15000 },
            { "case": "L", "member": "B1", "kind": "point", "value": -30000, "position": 0.5, "relative": true }
          ],
          "combinations": [ { "name": "SLS", "factors": { "D": 1.0, "L": 1.0 }, "kind": "service" } ],
          "autoCombinations": { "code": "SNI1727", "sds": 0.6 }
        }
        """;
}
