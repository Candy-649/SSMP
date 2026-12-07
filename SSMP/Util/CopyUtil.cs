using System;
using System.Collections.Generic;
using SSMP.Game.Client.Skin;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Util;

/// <summary>
/// Class for utilities on copying specific classes.
/// </summary>
internal static class CopyUtil {
    /// <summary>
    /// How many sheets of sprites have been copied, which numbers the objects that hold the copies.
    /// </summary>
    private static int _copiedSheets;

    /// <summary>
    /// What the name of a copy of a sheet of sprites has after the original's name, before its number.
    /// </summary>
    private const string SheetCopyMark = " (SSMP copy ";

    /// <summary>
    /// Whether a sheet of sprites is a copy made here, by its name.
    /// </summary>
    public static bool IsSheetCopy(string sheetName) => sheetName.Contains(SheetCopyMark, StringComparison.Ordinal);

    /// <summary>
    /// Make a copy of a tk2dSpriteAnimation instance, which will preserve internal references in the object.
    /// The targetObject parameter given is used to initialize Unity related components in.
    /// </summary>
    /// <param name="original">The original tk2dSpriteAnimation instance.</param>
    /// <param name="targetObject">The target object to initialize Unity components in.</param>
    /// <param name="copiedSheets">If given, filled with the copied sheets of sprites, each with the original it was
    /// copied from.</param>
    /// <param name="copies">If given, what was copied for the same object before, by original, which is used again and
    /// added to: another library of the same hero shares sheets of sprites with the first, and each is copied once.
    /// </param>
    /// <returns>A copied tk2dSpriteAnimation instance.</returns>
    public static tk2dSpriteAnimation SmartCopySpriteAnimation(
        tk2dSpriteAnimation original,
        GameObject targetObject,
        Dictionary<tk2dSpriteCollectionData, tk2dSpriteCollectionData>? copiedSheets = null,
        Dictionary<object, object>? copies = null
    ) {
        // Keep track of internal references between object in the original objects.
        // Every time we make a copy of an object we add the original object as a key and
        // the new object as a value. Then when we encounter an object in the original that we
        // already made a copy of, we can simply retrieve the value from this dictionary.
        // That way we preserve references between objects from the original.
        var objectDict = copies ?? new Dictionary<object, object>();

        var newSpriteAnimation = targetObject.AddComponent<tk2dSpriteAnimation>();

        var originalClips = original.clips;

        // The only member variable in the sprite animation class in the array with clips
        newSpriteAnimation.clips = new tk2dSpriteAnimationClip[originalClips.Length];

        for (var i = 0; i < originalClips.Length; i++) {
            var originalClip = originalClips[i];

            if (objectDict.ContainsKey(originalClip)) {
                newSpriteAnimation.clips[i] = (tk2dSpriteAnimationClip) objectDict[originalClip];
            } else {
                var newSpriteAnimationClip = SmartCopySpriteAnimationClip(originalClip, targetObject, objectDict);
                newSpriteAnimation.clips[i] = newSpriteAnimationClip;

                objectDict[originalClip] = newSpriteAnimationClip;
            }
        }

        if (copiedSheets != null) {
            foreach (var pair in objectDict) {
                if (pair.Key is tk2dSpriteCollectionData originalSheet && pair.Value is tk2dSpriteCollectionData copy) {
                    copiedSheets[copy] = originalSheet;
                }
            }
        }

        return newSpriteAnimation;
    }

    /// <summary>
    /// Make a copy of a sheet of sprites alone for the given object, as the sheets of a library are copied (see
    /// <see cref="SmartCopySpriteAnimation"/>).
    /// </summary>
    /// <param name="original">The original sheet.</param>
    /// <param name="targetObject">The object that the copy is kept under.</param>
    /// <param name="copies">What was copied for the same object before, by original, which is used again and added
    /// to.</param>
    /// <returns>The copy.</returns>
    public static tk2dSpriteCollectionData SmartCopySpriteCollection(
        tk2dSpriteCollectionData original,
        GameObject targetObject,
        Dictionary<object, object> copies
    ) {
        if (copies.TryGetValue(original, out var known)) {
            return (tk2dSpriteCollectionData) known;
        }

        var copy = SmartCopySpriteCollectionData(original, targetObject, copies);
        copies[original] = copy;
        return copy;
    }

    /// <summary>
    /// Make a copy of a tk2dSpriteAnimationClip instance, which will preserve internal references in the object.
    /// The targetObject parameter given is used to initialize Unity related components in.
    /// </summary>
    /// <param name="original">The original tk2dSpriteAnimationClip instance.</param>
    /// <param name="targetObject">The target object to initialize Unity components in.</param>
    /// <param name="objectDict">Dictionary containing references between objects in the original instance and
    /// the copied instance.</param>
    /// <returns>A copied tk2dSpriteAnimationClip instance.</returns>
    private static tk2dSpriteAnimationClip SmartCopySpriteAnimationClip(
        tk2dSpriteAnimationClip original,
        GameObject targetObject,
        Dictionary<object, object> objectDict
    ) {
        // Create a new instance and copy simple values
        var newAnimationClip = new tk2dSpriteAnimationClip {
            name = original.name,
            fps = original.fps,
            loopStart = original.loopStart,
            wrapMode = original.wrapMode
        };

        // Now we need to deep copy the frame array
        var originalFrames = original.frames;

        if (objectDict.ContainsKey(originalFrames)) {
            newAnimationClip.frames = (tk2dSpriteAnimationFrame[]) objectDict[originalFrames];
            return newAnimationClip;
        }

        newAnimationClip.frames = new tk2dSpriteAnimationFrame[originalFrames.Length];

        for (var i = 0; i < originalFrames.Length; i++) {
            var originalFrame = originalFrames[i];

            if (objectDict.ContainsKey(originalFrame)) {
                newAnimationClip.frames[i] = (tk2dSpriteAnimationFrame) objectDict[originalFrame];
            } else {
                var newAnimationFrame = SmartCopySpriteAnimationFrame(originalFrame, targetObject, objectDict);
                newAnimationClip.frames[i] = newAnimationFrame;

                objectDict[originalFrame] = newAnimationFrame;
            }
        }

        return newAnimationClip;
    }

    /// <summary>
    /// Make a copy of a tk2dSpriteAnimationFrame instance, which will preserve internal references in the object.
    /// The targetObject parameter given is used to initialize Unity related components in.
    /// </summary>
    /// <param name="original">The original tk2dSpriteAnimationFrame instance.</param>
    /// <param name="targetObject">The target object to initialize Unity components in.</param>
    /// <param name="objectDict">Dictionary containing references between objects in the original instance and
    /// the copied instance.</param>
    /// <returns>A copied tk2dSpriteAnimationFrame instance.</returns>
    private static tk2dSpriteAnimationFrame SmartCopySpriteAnimationFrame(
        tk2dSpriteAnimationFrame original,
        GameObject targetObject,
        Dictionary<object, object> objectDict
    ) {
        // Create a new instance and copy simply values
        var newAnimationFrame = new tk2dSpriteAnimationFrame {
            spriteId = original.spriteId,
            triggerEvent = original.triggerEvent,
            eventInfo = original.eventInfo,
            eventInt = original.eventInt,
            eventFloat = original.eventFloat
        };

        // Now we need to copy the sprite collection
        if (objectDict.ContainsKey(original.spriteCollection)) {
            newAnimationFrame.spriteCollection = (tk2dSpriteCollectionData) objectDict[original.spriteCollection];
        } else {
            var newSpriteCollectionData =
                SmartCopySpriteCollectionData(original.spriteCollection, targetObject, objectDict);
            newAnimationFrame.spriteCollection = newSpriteCollectionData;

            objectDict[original.spriteCollection] = newSpriteCollectionData;
        }

        return newAnimationFrame;
    }

    /// <summary>
    /// Make a copy of a tk2dSpriteCollectionData instance, which will preserve internal references in the object.
    /// The targetObject parameter given is used to initialize Unity related components in.
    /// </summary>
    /// <param name="original">The original tk2dSpriteCollectionData instance.</param>
    /// <param name="targetObject">The target object to initialize Unity components in.</param>
    /// <param name="objectDict">Dictionary containing references between objects in the original instance and
    /// the copied instance.</param>
    /// <returns>A copied tk2dSpriteCollectionData instance.</returns>
    private static tk2dSpriteCollectionData SmartCopySpriteCollectionData(
        tk2dSpriteCollectionData original,
        GameObject targetObject,
        Dictionary<object, object> objectDict
    ) {
        // What each sprite is drawn with is filled in only when its collection is first used (Init, through inst), and
        // the copy never fills it in itself: its own Init does nothing once it has materials. The character of another
        // player is copied when it is first made, early on, so a sprite of a collection that the local hero had not
        // drawn yet by then was copied with nothing to draw it with, and showed as a flat purple square - the other
        // player playing to a door that opens to the needolin, with sprites drawn for that alone. The original is set
        // up first, as the game sets it up the first time it draws from it.
        try {
            _ = original.inst;
        } catch (Exception e) {
            Logger.Warn($"Could not set up sprite collection '{original.spriteCollectionName}' before copying it: {e.Message}");
        }

        // Each copy sits on an object of its own, with a name of its own: a component takes the name of its object,
        // and when every copy sat on the character itself they all had its name. Silksong Customizer, which finds the
        // sheets it dresses by name, then stopped dressing anything at all, the player's own hero included. The name
        // is the original's with a number, which no skin names a folder after, so skin mods leave the copies alone
        var holder = new GameObject($"{original.name}{SheetCopyMark}{++_copiedSheets})");
        holder.transform.SetParent(targetObject.transform, false);
        var newSpriteCollectionData = holder.AddComponent<tk2dSpriteCollectionData>();

        newSpriteCollectionData.version = original.version;
        newSpriteCollectionData.materialIdsValid = original.materialIdsValid;
        newSpriteCollectionData.needMaterialInstance = original.needMaterialInstance;
        newSpriteCollectionData.premultipliedAlpha = original.premultipliedAlpha;
        newSpriteCollectionData.material = SmartCopyMaterial(original.material, objectDict);

        newSpriteCollectionData.materials = SmartCopyMaterialArray(original.materials, objectDict);
        newSpriteCollectionData.materialInsts = SmartCopyMaterialArray(original.materials, objectDict);

        // This is not a deep copy, but hopefully these array won't dynamically change
        newSpriteCollectionData.textureInsts = SmartCopyArray(original.textureInsts, objectDict);
        newSpriteCollectionData.textures = SmartCopyArray(original.textures, objectDict);
        newSpriteCollectionData.pngTextures = SmartCopyArray(original.pngTextures, objectDict);
        newSpriteCollectionData.materialPngTextureId = SmartCopyArray(original.materialPngTextureId, objectDict);

        newSpriteCollectionData.textureFilterMode = original.textureFilterMode;
        newSpriteCollectionData.textureMipMaps = original.textureMipMaps;
        newSpriteCollectionData.allowMultipleAtlases = original.allowMultipleAtlases;
        newSpriteCollectionData.spriteCollectionGUID = original.spriteCollectionGUID;
        newSpriteCollectionData.spriteCollectionName = original.spriteCollectionName;
        newSpriteCollectionData.assetName = original.assetName;
        newSpriteCollectionData.loadable = original.loadable;
        newSpriteCollectionData.invOrthoSize = original.invOrthoSize;
        newSpriteCollectionData.halfTargetHeight = original.halfTargetHeight;
        newSpriteCollectionData.buildKey = original.buildKey;
        newSpriteCollectionData.dataGuid = original.dataGuid;
        newSpriteCollectionData.managedSpriteCollection = original.managedSpriteCollection;
        newSpriteCollectionData.hasPlatformData = original.hasPlatformData;

        newSpriteCollectionData.spriteCollectionPlatforms =
            SmartCopyArray(original.spriteCollectionPlatforms, objectDict);
        newSpriteCollectionData.spriteCollectionPlatformGUIDs =
            SmartCopyArray(original.spriteCollectionPlatformGUIDs, objectDict);

        newSpriteCollectionData.Transient = original.Transient;

        // Now we smart copy the sprite definitions
        var originalDefinitions = original.spriteDefinitions;

        if (objectDict.ContainsKey(originalDefinitions)) {
            newSpriteCollectionData.spriteDefinitions = (tk2dSpriteDefinition[]) objectDict[originalDefinitions];
        } else {
            newSpriteCollectionData.spriteDefinitions = new tk2dSpriteDefinition[originalDefinitions.Length];
            for (var i = 0; i < originalDefinitions.Length; i++) {
                var originalDefinition = originalDefinitions[i];

                if (objectDict.ContainsKey(originalDefinition)) {
                    newSpriteCollectionData.spriteDefinitions[i] =
                        (tk2dSpriteDefinition) objectDict[originalDefinition];
                } else {
                    var newSpriteDefinition = SmartCopySpriteDefinition(originalDefinition, objectDict);
                    newSpriteCollectionData.spriteDefinitions[i] = newSpriteDefinition;

                    objectDict[originalDefinition] = newSpriteDefinition;
                }
            }
        }

        // Initialize sprite lookup dictionary after the sprite definitions are set
        newSpriteCollectionData.InitDictionary();

        return newSpriteCollectionData;
    }

    /// <summary>
    /// Make a copy of a tk2dSpriteDefinition instance, which will preserve internal references in the object.
    /// </summary>
    /// <param name="original">The original tk2dSpriteDefinition instance.</param>
    /// <param name="objectDict">Dictionary containing references between objects in the original instance and
    /// the copied instance.</param>
    /// <returns>A copied tk2dSpriteDefinition instance.</returns>
    private static tk2dSpriteDefinition SmartCopySpriteDefinition(
        tk2dSpriteDefinition original,
        Dictionary<object, object> objectDict
    ) {
        // A slash of the local hero's that draws from art of its own (see SlashSkin) is copied as the game has it, so
        // that the character of another player draws it as that player wears it
        var (material, materialInst, uvs) = SlashSkin.Original(original);

        var newSpriteDefinition = new tk2dSpriteDefinition {
            name = original.name,
            boundsData = SmartCopyArray(original.boundsData, objectDict),
            untrimmedBoundsData = SmartCopyArray(original.untrimmedBoundsData, objectDict),
            texelSize = original.texelSize,
            positions = SmartCopyArray(original.positions, objectDict),
            normals = SmartCopyArray(original.normals, objectDict),
            tangents = SmartCopyArray(original.tangents, objectDict),
            uvs = SmartCopyArray(uvs, objectDict),
            normalizedUvs = SmartCopyArray(original.normalizedUvs, objectDict),
            indices = SmartCopyArray(original.indices, objectDict),
            material = SmartCopyMaterial(material, objectDict),
            materialInst = SmartCopyMaterial(materialInst, objectDict),
            materialId = original.materialId,
            sourceTextureGUID = original.sourceTextureGUID,
            extractRegion = original.extractRegion,
            regionX = original.regionX,
            regionY = original.regionY,
            regionW = original.regionW,
            regionH = original.regionH,
            flipped = original.flipped,
            complexGeometry = original.complexGeometry,
            physicsEngine = original.physicsEngine,
            colliderType = original.colliderType,
            // We do not deep copy this as we probably want to preserve these colliders
            customColliders = original.customColliders,
            colliderVertices = original.colliderVertices,
            colliderIndicesFwd = original.colliderIndicesFwd,
            colliderIndicesBack = original.colliderIndicesBack,
            colliderConvex = original.colliderConvex,
            colliderSmoothSphereCollisions = original.colliderSmoothSphereCollisions,
            polygonCollider2D = original.polygonCollider2D,
            edgeCollider2D = original.edgeCollider2D,
            attachPoints = original.attachPoints
        };

        return newSpriteDefinition;
    }

    /// <summary>
    /// Make a copy of a Material instance, which will preserve internal references in the object.
    /// </summary>
    /// <param name="original">The original Material instance.</param>
    /// <param name="objectDict">Dictionary containing references between objects in the original instance and
    /// the copied instance.</param>
    /// <returns>A copied Material instance.</returns>
    private static Material? SmartCopyMaterial(Material? original, Dictionary<object, object> objectDict) {
        // First check whether the given material is null, because then we can return null as well
        if (original == null) {
            return null;
        }

        if (objectDict.TryGetValue(original, out var value)) {
            return (Material) value;
        }

        var newMaterial = new Material(original);
        objectDict[original] = newMaterial;

        return newMaterial;
    }

    /// <summary>
    /// Make a copy of an array of Material instances, which will preserve internal references in the object.
    /// </summary>
    /// <param name="original">The original array of Material instances.</param>
    /// <param name="objectDict">Dictionary containing references between objects in the original instance and
    /// the copied instance.</param>
    /// <returns>A copied array of Material instances.</returns>
    private static Material?[] SmartCopyMaterialArray(Material[] original, Dictionary<object, object> objectDict) {
        if (objectDict.TryGetValue(original, out var value)) {
            return (Material[]) value;
        }

        var newMaterials = new Material?[original.Length];
        for (var i = 0; i < original.Length; i++) {
            newMaterials[i] = SmartCopyMaterial(original[i], objectDict);
        }

        objectDict[original] = newMaterials;

        return newMaterials;
    }

    /// <summary>
    /// Make a copy of an array, which will preserve internal references in the objects.
    /// </summary>
    /// <param name="original">The original array.</param>
    /// <param name="objectDict">Dictionary containing references between objects in the original instance and
    /// the copied instance.</param>
    /// <typeparam name="T">The type of the objects in the array.</typeparam>
    /// <returns>A copied array.</returns>
    private static T[] SmartCopyArray<T>(T[] original, Dictionary<object, object> objectDict) {
        if (objectDict.ContainsKey(original)) {
            return (T[]) objectDict[original];
        }

        var newArray = new T[original.Length];
        for (var i = 0; i < original.Length; i++) {
            newArray[i] = original[i];
        }

        objectDict[original] = newArray;

        return newArray;
    }
}
