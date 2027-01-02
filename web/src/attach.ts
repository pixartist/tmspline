import * as THREE from "three";
import type { CatalogItem } from "./placeables";

/**
 * Where an item attached to another one is, in that item's own space (X across, Y up, Z along): its origin, and how it
 * is turned (a quaternion x, y, z, w). As TrackObject.pos and rot.
 */
export interface Attachment {
  pos: [number, number, number];
  rot: [number, number, number, number];
  /** Snapped magnet to magnet (as the game does); false: set on the other item's surface. */
  magnets: boolean;
  /** How many ways there are to choose from (the item's magnets), for the hint. */
  choices: number;
}

const DEG = Math.PI / 180;
const ONE = new THREE.Vector3(1, 1, 1);

/**
 * An item's magnets as frames in its own space: at the magnet, +Z the way it faces (out of the item). The game gives
 * them as a position and yaw, pitch, roll in degrees, turned as its items are: Ry(yaw)·Rz(roll)·Rx(pitch) (none of the game's has a roll).
 */
export function magnetFrames(item: CatalogItem): THREE.Matrix4[] {
  const m = item.magnets ?? [];
  const frames: THREE.Matrix4[] = [];
  for (let i = 0; i + 5 < m.length; i += 6)
    frames.push(new THREE.Matrix4().compose(new THREE.Vector3(m[i], m[i + 1], m[i + 2]),
      new THREE.Quaternion().setFromEuler(new THREE.Euler(m[i + 4] * DEG, m[i + 3] * DEG, m[i + 5] * DEG, "YZX")), ONE));
  return frames;
}

function attachment(local: THREE.Matrix4, magnets: boolean, choices: number): Attachment {
  const p = new THREE.Vector3(), q = new THREE.Quaternion(), s = new THREE.Vector3();
  local.decompose(p, q, s);
  const r = (v: number) => Math.round(v * 1e5) / 1e5 + 0;
  return { pos: [r(p.x), r(p.y), r(p.z)], rot: [r(q.x), r(q.y), r(q.z), r(q.w)], magnets, choices };
}

/**
 * Where `item` goes when it is attached to `target` at a place on it (`hit` and the surface's `normal` there, both in
 * the target's own space).
 *
 * Both have magnets: the target's magnet nearest to the place takes one of the item's, face to face (the two magnets
 * look at each other and keep the same up, as the game snaps them). Which of the item's magnets: by default the one
 * that turns the item least against the target (a tube goes on straight); `choice` steps through the others. `spin`
 * (degrees) turns the item about the magnets' axis.
 *
 * Otherwise, or with `surface`: the item keeps the target's orientation (turned by `spin` about the side it is on) and
 * is set with its box against the place, at the nearest step of its own snap grid counted from the target's origin.
 */
export function attachItem(target: CatalogItem, item: CatalogItem, hit: THREE.Vector3, normal: THREE.Vector3,
  options: { choice?: number; spin?: number; surface?: boolean } = {}): Attachment {
  const spin = (options.spin ?? 0) * DEG;
  const theirs = magnetFrames(target), own = magnetFrames(item);
  if (!options.surface && theirs.length > 0 && own.length > 0) {
    const p = new THREE.Vector3();
    let nearest = theirs[0], best = Infinity;
    for (const frame of theirs) {
      const d = p.setFromMatrixPosition(frame).distanceToSquared(hit);
      if (d < best) { best = d; nearest = frame; }
    }
    // Face to face: the item's magnet frame is the target's, turned half round about its up.
    const facing = nearest.clone().multiply(new THREE.Matrix4().makeRotationY(Math.PI));
    const q = new THREE.Quaternion();
    const turned = own.map((frame, index) => {
      const local = facing.clone().multiply(frame.clone().invert());
      return { index, straight: Math.abs(q.setFromRotationMatrix(local).w) };
    }).sort((a, b) => b.straight - a.straight || a.index - b.index);
    const count = turned.length;
    const pick = own[turned[(((options.choice ?? 0) % count) + count) % count].index];
    return attachment(facing.multiply(new THREE.Matrix4().makeRotationZ(spin)).multiply(pick.clone().invert()), true, count);
  }

  // The side of the target the place is on: the axis its surface faces most.
  const n = [normal.x, normal.y, normal.z];
  let axis = 1;
  for (const k of [0, 2]) if (Math.abs(n[k]) > Math.abs(n[axis]) + 1e-6) axis = k;
  const sign = n[axis] < 0 ? -1 : 1;
  const about = new THREE.Vector3().setComponent(axis, sign);
  const rot = new THREE.Quaternion().setFromAxisAngle(about, spin);
  // The item's box as it is turned.
  const [x0, x1, y0, y1, z0, z1] = item.box;
  const turnedBox = new THREE.Box3();
  for (const x of [x0, x1]) for (const y of [y0, y1]) for (const z of [z0, z1]) turnedBox.expandByPoint(new THREE.Vector3(x, y, z).applyQuaternion(rot));
  const steps = [item.grid?.[0] ?? 0, item.grid?.[1] ?? 0, item.grid?.[0] ?? 0];
  const at = [hit.x, hit.y, hit.z];
  const pos = at.map((v, k) => {
    if (k === axis) return v - (sign > 0 ? turnedBox.min.getComponent(k) : turnedBox.max.getComponent(k));
    return steps[k] > 0 ? Math.round(v / steps[k]) * steps[k] : v;
  });
  return attachment(new THREE.Matrix4().compose(new THREE.Vector3(pos[0], pos[1], pos[2]), rot, ONE), false, 1);
}
