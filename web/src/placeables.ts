// The game's items a road can carry (track objects of kind "Item"): the catalogue comes from the core
// (PlaceableItems in TmSpline.Core, the only list of them), so the editor, its stand-ins and the export agree.

import { loadItemCatalogJson } from "./core";

/** An option of a kind (size, shape, motion, colour variant ...) with its values in the order they are listed. */
export interface ItemAxis { key: string; label: string; values: { value: string; label: string }[] }
/** One of the game's items: its name in the game and its value on each of its kind's options. */
export interface CatalogItem { name: string; options: string[] }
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
