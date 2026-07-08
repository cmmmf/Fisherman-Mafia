#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Generates a flat, circular Unity Terrain to use as a map base.
/// The terrain itself is a normal square heightmap (fully sculptable later),
/// masked to a circle using Terrain Holes so the play area reads as round.
/// </summary>
public static class CircularTerrainGenerator
{
    private const float Radius = 100f;
    private const float TerrainSize = Radius * 2f;
    private const float MaxHeight = 30f; // headroom for future sculpting
    private const int HeightmapResolution = 513; // must be 2^n + 1

    private const string TerrainDataFolder = "Assets/Data/Terrain";
    private const string TerrainDataAssetPath = TerrainDataFolder + "/MapTerrainData.asset";
    private const string TerrainObjectName = "MapTerrain";

    [MenuItem("Tools/Map/Generate Circular Terrain")]
    public static void GenerateCircularTerrain()
    {
        if (!Directory.Exists(TerrainDataFolder))
        {
            Directory.CreateDirectory(TerrainDataFolder);
            AssetDatabase.Refresh();
        }

        var terrainData = AssetDatabase.LoadAssetAtPath<TerrainData>(TerrainDataAssetPath);
        var isNewAsset = terrainData == null;
        if (isNewAsset)
        {
            terrainData = new TerrainData();
        }

        terrainData.heightmapResolution = HeightmapResolution;
        terrainData.size = new Vector3(TerrainSize, MaxHeight, TerrainSize);
        terrainData.SetHeights(0, 0, new float[HeightmapResolution, HeightmapResolution]);
        ApplyCircularHoles(terrainData);

        if (isNewAsset)
        {
            AssetDatabase.CreateAsset(terrainData, TerrainDataAssetPath);
        }
        else
        {
            EditorUtility.SetDirty(terrainData);
        }

        var existingTerrainGO = GameObject.Find(TerrainObjectName);
        GameObject terrainGO;
        if (existingTerrainGO != null && existingTerrainGO.TryGetComponent<Terrain>(out _))
        {
            terrainGO = existingTerrainGO;
        }
        else
        {
            terrainGO = Terrain.CreateTerrainGameObject(terrainData);
            terrainGO.name = TerrainObjectName;
            Undo.RegisterCreatedObjectUndo(terrainGO, "Generate Circular Terrain");
        }

        terrainGO.layer = (int)LayerIndex.Ground;
        terrainGO.transform.position = new Vector3(-TerrainSize / 2f, 0f, -TerrainSize / 2f);

        AssetDatabase.SaveAssets();
        EditorUtility.SetDirty(terrainGO);
        Selection.activeGameObject = terrainGO;

        Debug.Log($"[CircularTerrainGenerator] Flat circular terrain ready (radius {Radius}m, size {TerrainSize}x{TerrainSize}m) -> '{TerrainDataAssetPath}'.");
    }

    private static void ApplyCircularHoles(TerrainData terrainData)
    {
        var holesResolution = terrainData.holesResolution;
        var holes = new bool[holesResolution, holesResolution];

        var center = holesResolution / 2f;
        var worldUnitsPerCell = TerrainSize / holesResolution;
        var radiusInCells = Radius / worldUnitsPerCell;
        var radiusInCellsSqr = radiusInCells * radiusInCells;

        for (var y = 0; y < holesResolution; y++)
        {
            for (var x = 0; x < holesResolution; x++)
            {
                var dx = (x + 0.5f) - center;
                var dy = (y + 0.5f) - center;
                // true = terrain visible/solid, false = hole
                holes[y, x] = (dx * dx + dy * dy) <= radiusInCellsSqr;
            }
        }

        terrainData.SetHoles(0, 0, holes);
    }
}
#endif
