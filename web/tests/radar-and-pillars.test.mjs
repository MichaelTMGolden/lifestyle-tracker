import test from 'node:test'
import assert from 'node:assert/strict'
import { clampSpoke, radarLabelAnchor, radarPolygonPoints, radarVertex } from '../src/ui/radarMath.ts'

test('clampSpoke bounds finite values between 0 and max and handles non-finite inputs', () => {
  assert.equal(clampSpoke(4.25), 4.25)
  assert.equal(clampSpoke(-3), 0)
  assert.equal(clampSpoke(14), 10)
  assert.equal(clampSpoke(Number.NaN), 0)
})

test('radarVertex places spoke 0 at 12 oclock and advances clockwise', () => {
  const top = radarVertex(0, 4, 10, 100, 150, 150, 10)
  assert.deepEqual(top, { x: 150, y: 50 })

  const right = radarVertex(1, 4, 10, 100, 150, 150, 10)
  assert.deepEqual(right, { x: 250, y: 150 })

  const bottom = radarVertex(2, 4, 5, 100, 150, 150, 10)
  assert.deepEqual(bottom, { x: 150, y: 200 })
})

test('radarPolygonPoints and radarLabelAnchor match spoke geometry', () => {
  const pts = radarPolygonPoints([10, 10, 10, 10], 100, 150, 150, 10)
  assert.equal(pts, '150,50 250,150 150,250 50,150')

  assert.equal(radarLabelAnchor(0, 6), 'middle')
  assert.equal(radarLabelAnchor(1, 6), 'start')
  assert.equal(radarLabelAnchor(4, 6), 'end')
})
