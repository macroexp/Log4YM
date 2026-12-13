import { describe, it, expect } from 'vitest';
import L from 'leaflet';
import {
  centerInVisibleArea,
  cockpitLayout,
  COCKPIT_MAX_GLOBE,
  COCKPIT_MIN_GLOBE,
  COCKPIT_SIDEBAR_WIDTH,
} from '../../utils/mapCockpit';

describe('cockpitLayout', () => {
  it('keeps the original 700px globe on a large panel', () => {
    const layout = cockpitLayout(1920, 1000);
    expect(layout).toEqual({
      showGlobe: true,
      globeSize: 700,
      globeLeft: -100,
      bulgeLeft: 198,
      bulgeWidth: 402,
      circleLeft: -298,
      coveredWidth: 600,
    });
  });

  it('scales the globe with the panel width', () => {
    const layout = cockpitLayout(1000, 1000);
    expect(layout.globeSize).toBe(400);
    expect(layout.coveredWidth).toBeLessThanOrEqual(1000 * 0.4);
  });

  it('scales the globe with the panel height', () => {
    const layout = cockpitLayout(1920, 500);
    expect(layout.globeSize).toBe(450);
  });

  it('never covers more than 40% of the panel width while the globe shows', () => {
    for (let width = 600; width <= 2400; width += 50) {
      const layout = cockpitLayout(width, 1000);
      if (layout.showGlobe) expect(layout.coveredWidth).toBeLessThanOrEqual(Math.max(COCKPIT_SIDEBAR_WIDTH, width * 0.4));
    }
  });

  it('keeps the bulge geometry in step with the globe', () => {
    for (const [w, h] of [[900, 800], [1300, 700], [1920, 1080]]) {
      const l = cockpitLayout(w, h);
      // The bulge circle and the globe are the same circle
      expect(l.bulgeLeft + l.circleLeft).toBe(l.globeLeft);
      // The bulge box ends where the globe ends
      expect(l.bulgeLeft + l.bulgeWidth).toBe(l.globeLeft + l.globeSize);
      expect(l.globeSize).toBeLessThanOrEqual(COCKPIT_MAX_GLOBE);
    }
  });

  it('drops the globe when the panel is too small for it', () => {
    const narrow = cockpitLayout(700, 1000);
    expect(narrow.showGlobe).toBe(false);
    expect(narrow.coveredWidth).toBe(COCKPIT_SIDEBAR_WIDTH);
    expect(cockpitLayout(1920, 300).showGlobe).toBe(false);
    expect(cockpitLayout(0, 0).showGlobe).toBe(false);
    expect(cockpitLayout(COCKPIT_MIN_GLOBE / 0.4, 1000).showGlobe).toBe(true);
  });
});

describe('centerInVisibleArea', () => {
  const crs = L.CRS.EPSG3857;
  const map = {
    project: (latlng: L.LatLngExpression, zoom?: number) => crs.latLngToPoint(L.latLng(latlng), zoom ?? 5),
    unproject: (point: L.PointExpression, zoom?: number) => crs.pointToLatLng(L.point(point), zoom ?? 5),
  } as Pick<L.Map, 'project' | 'unproject'>;

  it('returns the target itself with nothing covered', () => {
    expect(centerInVisibleArea(map, [53.5, -7], 5, 0)).toEqual(L.latLng(53.5, -7));
  });

  it('moves the center west by half the covered width, so the target sits mid-way in the rest', () => {
    const target: [number, number] = [53.5, -7];
    const center = centerInVisibleArea(map, target, 5, 600);
    const shift = map.project(target, 5).subtract(map.project(center, 5));
    expect(shift.x).toBeCloseTo(300, 6);
    expect(shift.y).toBeCloseTo(0, 6);
    expect(center.lng).toBeLessThan(-7);
    expect(center.lat).toBeCloseTo(53.5, 6);
  });
});
