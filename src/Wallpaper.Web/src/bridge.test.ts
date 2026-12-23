import { afterEach, expect, it, vi } from 'vitest'

afterEach(() => vi.unstubAllGlobals())

async function bridgeFixture() {
  vi.resetModules()
  const postMessage = vi.fn()
  const addEventListener = vi.fn()
  const requestAnimationFrame = vi.fn(() => {
    throw new Error('Animation frames are unavailable while the wallpaper window is hidden')
  })
  vi.stubGlobal('requestAnimationFrame', requestAnimationFrame)
  vi.stubGlobal('window', { chrome: { webview: { postMessage, addEventListener } } })
  return { ...(await import('./dashboard')), postMessage, addEventListener, requestAnimationFrame }
}

it('waits for a dashboard commit before notifying the native host, without a paint callback', async () => {
  const fixture = await bridgeFixture()
  fixture.connectDashboard()
  expect(fixture.addEventListener).toHaveBeenCalledWith('message', expect.any(Function))
  expect(fixture.postMessage).not.toHaveBeenCalled()

  fixture.reportDashboardReady()
  fixture.reportDashboardReady()

  expect(fixture.postMessage.mock.calls).toEqual([[{ type: 'ready' }]])
  expect(fixture.requestAnimationFrame).not.toHaveBeenCalled()
})

it('suppresses a queued readiness signal if rendering has already failed', async () => {
  const fixture = await bridgeFixture()
  fixture.connectDashboard()
  fixture.reportRenderFailure()

  fixture.reportDashboardReady()

  expect(fixture.postMessage.mock.calls).toEqual([[{ type: 'render-failed' }]])
})

it('does not schedule paint callbacks with diagnostics off and still processes incoming data', async () => {
  const fixture = await bridgeFixture()
  fixture.connectDashboard()
  const send = (data: object) => fixture.addEventListener.mock.calls[0][1]({ data })
  const observed = vi.fn()
  fixture.dashboard.subscribeVisibility(observed)
  send({ type: 'renderPolicy', covered: true, diagnostics: false })
  send({ type: 'delta', sequence: 1, points: [{ time: 60, price: 28 }] })
  expect(fixture.dashboard.getVisibility()).toBe('covered')
  expect(fixture.dashboard.getPoints()).toEqual([{ time: 60, price: 28 }])
  send({ type: 'renderPolicy', covered: true, diagnostics: false })
  expect(observed).toHaveBeenCalledOnce()
  send({ type: 'renderPolicy', covered: false, diagnostics: false })
  send({ type: 'delta', sequence: 2, points: [{ time: 60, price: 29 }] })
  expect(fixture.dashboard.getVisibility()).toBe('visible')
  expect(fixture.dashboard.getPoints()).toEqual([{ time: 60, price: 29 }])
  expect(fixture.requestAnimationFrame).not.toHaveBeenCalled()
  expect(fixture.postMessage).not.toHaveBeenCalled()
})

it('cancels a pending acknowledgment when the diagnostic session ends and allows another session', async () => {
  const fixture = await bridgeFixture()
  const queue = new Map<number, () => void>()
  let next = 1
  vi.stubGlobal('requestAnimationFrame', (callback: () => void) => {
    queue.set(next, callback)
    return next++
  })
  vi.stubGlobal('cancelAnimationFrame', (id: number) => queue.delete(id))
  const tick = () => {
    const pending = [...queue.values()]
    queue.clear()
    pending.forEach(cb => cb())
  }
  fixture.connectDashboard()
  const send = (data: object) => fixture.addEventListener.mock.calls[0][1]({ data })
  send({ type: 'delta', sequence: 1 })
  tick()
  expect(queue.size).toBe(1)
  send({ type: 'renderPolicy', covered: false, diagnostics: false })
  expect(queue.size).toBe(0)
  send({ type: 'renderPolicy', covered: true, diagnostics: true })
  send({ type: 'delta', sequence: 2 })
  tick()
  expect(fixture.postMessage).not.toHaveBeenCalled()
  tick()
  expect(fixture.postMessage.mock.calls).toEqual([[{ type: 'rendered', sequence: 2 }]])
})
