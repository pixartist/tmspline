// The game's items a road can carry (track objects of kind "Item"): the catalogue comes from the core
// (PlaceableItems in TmSpline.Core, the only list of them), so the editor, its stand-ins and the export agree.

import { loadItemCatalogJson } from "./core";

/** An option of a kind (size, shape, motion, colour variant ...) with its values in the order they are listed. */
export interface ItemAxis { key: string; label: string; values: { value: string; label: string }[] }
/**
 * One of the game's items: its name in the game and its value on each of its kind's options; and how it stands on a
 * road (as PlacedItems in the core places it), for the ghost while placing.
 */
export interface CatalogItem {
  name: string;
  options: string[];
  /** Its extent in its own space: min and max X (across), Y (up), Z (along). */
  box: [number, number, number, number, number, number];
  /** The height in its own space that sits on the road. */
  ground: number;
  /** Its stand-in's colour while it has the game's Default colour (hex RGB). */
  tint: string;
  /** Degrees it is turned by when the object's turn is 0. */
  turn?: number;
  /** Placed by the middle of its box, not by its origin. */
  centred?: boolean;
  /** Its model is mostly one of the game's see-through planes (a gate's): the editor draws that plane in the tint. */
  plane?: boolean;
  /** One of the game's race gates: what it is to the race (the export says so in the map). */
  waypoint?: "Start" | "Checkpoint" | "Finish" | "StartFinish";
  /** As wide whichever way it faces. */
  round?: boolean;
  /** The steps of the game's snap grid for it: level and up, in meters (0: none). */
  grid?: [number, number];
  /**
   * Its magnets, where the game attaches other items to it: six numbers each, x, y, z in its own space, then yaw, pitch
   * and roll in degrees of the way the magnet faces (see attach.ts).
   */
  magnets?: number[];
}
/** A kind of item, as the menu offers it: the game's items that are the same thing in other sizes, shapes or colours. */
export interface ItemFamily {
  key: string;
  label: string;
  /** The menu's heading it stands under. */
  group: string;
  /** Obstacles: kept inside the driving surface, not built in a gap. The others may also stand beside the road. */
  onRoad: boolean;
  axes: ItemAxis[];
  /** The first one is the kind's default. */
  items: CatalogItem[];
}

export interface ItemCatalog {
  families: ItemFamily[];
  byName: Map<string, { family: ItemFamily; item: CatalogItem }>;
}

/** The item a new track gets when nothing else was chosen (as the core's default). */
export const DEFAULT_ITEM = "ObstaclePillar2m";

let catalog: ItemCatalog | null = null;
let loading: Promise<ItemCatalog> | null = null;

/** The catalogue once the core has given it, else null (the core starts with the editor). */
export const itemCatalog = (): ItemCatalog | null => catalog;

export function loadItemCatalog(): Promise<ItemCatalog> {
  loading ??= loadItemCatalogJson().then((json) => {
    const families = (JSON.parse(json) as { families: ItemFamily[] }).families;
    const byName = new Map<string, { family: ItemFamily; item: CatalogItem }>();
    for (const family of families) for (const item of family.items) byName.set(item.name, { family, item });
    return (catalog = { families, byName });
  });
  return loading;
}

/** The kind of a game item, or undefined: the catalogue is not there yet or has no such item. */
export const itemFamily = (name: string | undefined): ItemFamily | undefined => catalog?.byName.get(name ?? DEFAULT_ITEM)?.family;

/** The colour a game item's see-through plane is drawn in (a gate's), or undefined: it has none to draw. */
export function itemPlane(name: string | undefined): number | undefined {
  const item = catalog?.byName.get(name ?? DEFAULT_ITEM)?.item;
  return item?.plane ? parseInt(item.tint, 16) : undefined;
}

/** A game item's name for people: its kind, e.g. "Turnstile". */
export const itemLabel = (name: string | undefined): string => itemFamily(name)?.label ?? name ?? "Item";

/**
 * An option's values that exist for the item's values on the options before it (the options narrow down in their
 * order: a 2 m turnstile has other arms than a 4 m one).
 */
export function axisValues(family: ItemFamily, item: CatalogItem, axis: number): { value: string; label: string }[] {
  const there = new Set(family.items.filter((i) => i.options.slice(0, axis).every((v, k) => v === item.options[k])).map((i) => i.options[axis]));
  return family.axes[axis].values.filter((v) => there.has(v.value));
}

/**
 * The item of the kind after one option changed: the options before it stay, and of those after it as many as the
 * game has an item for (in their order), else the first there is.
 */
export function withOption(family: ItemFamily, item: CatalogItem, axis: number, value: string): CatalogItem {
  let candidates = family.items.filter((i) => i.options[axis] === value && i.options.slice(0, axis).every((v, k) => v === item.options[k]));
  if (candidates.length === 0) candidates = family.items.filter((i) => i.options[axis] === value);
  if (candidates.length === 0) return item;
  for (let k = axis + 1; k < family.axes.length; k++) {
    const same = candidates.filter((i) => i.options[k] === item.options[k]);
    if (same.length > 0) candidates = same;
  }
  return candidates[0];
}

/** Whether the kind's items come in colours of their own (separate game items, e.g. the curve signs). */
export const hasColorVariants = (family: ItemFamily): boolean => family.axes.some((a) => a.key === "Color");
