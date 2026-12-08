/**
 * Unit tests for lib/commands/actions.ts
 */
import assert from 'node:assert/strict';
import {beforeEach, describe, it, mock} from 'node:test';

import {W3C_ELEMENT_KEY, errors} from 'appium/driver.js';

import {Key} from '../../lib/constants.js';
import {createMockDriver} from '../fixtures/driver.js';
import {
  assertCalledTimes,
  assertCalledWith,
  assertNotCalled,
  assertNthCalledWith,
  clearCalls,
  mockModule,
  queueResolved,
} from '../helpers/mock.js';
import {createUser32Mock, mockUser32} from '../helpers/user32.js';

const user32 = createUser32Mock();
const sleep = mock.fn(async (_ms: number) => undefined);

mockUser32(user32);
mockModule('asyncbox', {...(await import('asyncbox')), sleep});

const {
  handleKeyAction,
  handleKeyActionSequence,
  handleMouseMoveAction,
  handleSingleMousePointerAction,
  handleSingleWheelAction,
  performActions,
  releaseActions,
} = await import('../../lib/commands/actions.js');

function createActionsDriver(caps: Record<string, unknown> = {}) {
  const driver = createMockDriver({caps}) as any;
  driver.keyboardState = {
    shift: false,
    ctrl: false,
    meta: false,
    alt: false,
    pressed: new Set<string>(),
  };
  driver.mouseButtonsDown = new Set<number>();
  driver.handleKeyAction = handleKeyAction;
  driver.handleSingleMousePointerAction = handleSingleMousePointerAction;
  driver.handleSingleWheelAction = handleSingleWheelAction;
  driver.handleMouseMoveAction = handleMouseMoveAction;
  return driver;
}

describe('actions', () => {
  beforeEach(() => {
    clearCalls(...Object.values(user32), sleep);
  });

  describe('performActions', () => {
    it('rejects touch and pen pointer types with NotImplementedError', async () => {
      const driver = createActionsDriver();
      await assert.rejects(
        performActions.call(driver, [{type: 'pointer', id: 'p1', parameters: {pointerType: 'touch'}, actions: []}]),
        errors.NotImplementedError,
      );
      await assert.rejects(
        performActions.call(driver, [{type: 'pointer', id: 'p2', parameters: {pointerType: 'pen'}, actions: []}]),
        errors.NotImplementedError,
      );
    });

    it('rejects unknown action sequence types with InvalidArgumentError', async () => {
      const driver = createActionsDriver();
      await assert.rejects(
        performActions.call(driver, [{type: 'gamepad' as any, id: 'g1', actions: []}]),
        errors.InvalidArgumentError,
      );
    });

    it('handles an empty sequence list without dispatching input', async () => {
      const driver = createActionsDriver();
      await performActions.call(driver, []);
      assertNotCalled(user32.keyDown);
      assertNotCalled(user32.mouseDown);
      assertNotCalled(sleep);
    });

    it('replays key, pointer, wheel, and none sequences tick-by-tick', async () => {
      const driver = createActionsDriver();
      queueResolved(driver.sendCommand, {x: 10, y: 20, width: 800, height: 600});

      const events: string[] = [];
      user32.keyDown.mock.mockImplementation((key: string) => {
        events.push(`keyDown:${key}`);
      });
      user32.keyUp.mock.mockImplementation((key: string) => {
        events.push(`keyUp:${key}`);
      });
      user32.mouseMoveRelative.mock.mockImplementation(async () => {
        events.push('mouseMoveRelative');
      });
      user32.mouseDown.mock.mockImplementation((button: number) => {
        events.push(`mouseDown:${button}`);
      });
      user32.mouseUp.mock.mockImplementation((button: number) => {
        events.push(`mouseUp:${button}`);
      });
      user32.mouseMoveAbsolute.mock.mockImplementation(async () => {
        events.push('mouseMoveAbsolute');
      });
      user32.mouseScroll.mock.mockImplementation(() => {
        events.push('mouseScroll');
      });
      sleep.mock.mockImplementation(async (ms: number) => {
        events.push(`sleep:${ms}`);
      });

      try {
        await performActions.call(driver, [
          {
            type: 'key',
            id: 'kb',
            actions: [
              {type: 'keyDown', value: 'a'},
              {type: 'keyUp', value: 'a'},
            ],
          },
          {
            type: 'pointer',
            id: 'mouse',
            parameters: {pointerType: 'mouse'},
            actions: [
              {type: 'pointerMove', origin: 'pointer', x: 15, y: -5, duration: 10},
              {type: 'pointerDown', button: 0},
              {type: 'pointerUp', button: 0},
            ],
          },
          {
            type: 'wheel',
            id: 'wheel',
            actions: [{type: 'scroll', origin: 'viewport', x: 5, y: 8, deltaX: 0, deltaY: -120, duration: 25}],
          },
          {
            type: 'none',
            id: 'wait',
            actions: [{type: 'pause', duration: 40}],
          },
        ]);
      } finally {
        for (const fn of [
          user32.keyDown,
          user32.keyUp,
          user32.mouseMoveRelative,
          user32.mouseDown,
          user32.mouseUp,
          user32.mouseMoveAbsolute,
          user32.mouseScroll,
          sleep,
        ]) {
          fn.mock.restore();
        }
      }

      assertCalledWith(user32.keyDown, 'a');
      assertCalledWith(user32.keyUp, 'a');
      assertCalledWith(user32.mouseMoveRelative, 15, -5, 10, undefined);
      assertCalledWith(user32.mouseDown, 0);
      assertCalledWith(user32.mouseUp, 0);
      assertCalledWith(user32.mouseMoveAbsolute, 15, 28, 0, undefined);
      assertCalledWith(user32.mouseScroll, 0, -120);
      assertCalledWith(sleep, 25);
      assertCalledWith(sleep, 40);

      // Tick 0 (keyDown, mouseMoveRelative, wheel move+scroll+sleep(25), pause(40))
      // must finish before Tick 1 (keyUp, mouseDown), which must finish before Tick 2 (mouseUp).
      const tick0Max = Math.max(
        events.indexOf('keyDown:a'),
        events.indexOf('mouseMoveRelative'),
        events.indexOf('mouseMoveAbsolute'),
        events.indexOf('mouseScroll'),
        events.indexOf('sleep:25'),
        events.indexOf('sleep:40'),
      );
      const tick1Min = Math.min(events.indexOf('keyUp:a'), events.indexOf('mouseDown:0'));
      const tick1Max = Math.max(events.indexOf('keyUp:a'), events.indexOf('mouseDown:0'));
      const tick2Idx = events.indexOf('mouseUp:0');
      assert.ok(tick0Max >= 0 && tick0Max < tick1Min, `Expected tick 0 before tick 1, got: ${events.join(', ')}`);
      assert.ok(tick1Max < tick2Idx, `Expected tick 1 before tick 2, got: ${events.join(', ')}`);
      assert.ok(
        events.indexOf('mouseMoveAbsolute') < events.indexOf('mouseScroll') &&
          events.indexOf('mouseScroll') < events.indexOf('sleep:25'),
        `Expected wheel steps in order, got: ${events.join(', ')}`,
      );
      assert.equal(driver.mouseButtonsDown.size, 0);
      assert.equal(driver.keyboardState.pressed.size, 0);
    });
  });

  describe('handleKeyActionSequence', () => {
    it('executes each key action in order', async () => {
      const driver = createActionsDriver();
      await handleKeyActionSequence.call(driver, {
        type: 'key',
        id: 'kb',
        actions: [
          {type: 'keyDown', value: Key.SHIFT},
          {type: 'keyDown', value: 'x'},
          {type: 'keyUp', value: 'x'},
          {type: 'keyUp', value: Key.SHIFT},
        ],
      });

      assertNthCalledWith(user32.keyDown, 1, Key.SHIFT);
      assertNthCalledWith(user32.keyDown, 2, 'x');
      assertNthCalledWith(user32.keyUp, 1, 'x');
      assertNthCalledWith(user32.keyUp, 2, Key.SHIFT);
      assertNthCalledWith(user32.keyUp, 3, Key.R_SHIFT);
      assert.equal(driver.keyboardState.shift, false);
      assert.equal(driver.keyboardState.pressed.size, 0);
    });
  });

  describe('handleSingleMousePointerAction', () => {
    it('tracks pressed buttons across pointerDown and pointerUp', async () => {
      const driver = createActionsDriver();
      await handleSingleMousePointerAction.call(driver, {type: 'pointerDown', button: 2});
      assertCalledWith(user32.mouseDown, 2);
      assert.equal(driver.mouseButtonsDown.has(2), true);

      await handleSingleMousePointerAction.call(driver, {type: 'pointerUp', button: 2});
      assertCalledWith(user32.mouseUp, 2);
      assert.equal(driver.mouseButtonsDown.has(2), false);
    });

    it('sleeps on pause only when duration is truthy', async () => {
      const driver = createActionsDriver();
      await handleSingleMousePointerAction.call(driver, {type: 'pause', duration: 0});
      assertNotCalled(sleep);

      await handleSingleMousePointerAction.call(driver, {type: 'pause', duration: 75});
      assertCalledWith(sleep, 75);
    });

    it('throws InvalidArgumentError for unknown pointer action types', async () => {
      const driver = createActionsDriver();
      await assert.rejects(
        handleSingleMousePointerAction.call(driver, {type: 'pointerCancel'} as any),
        errors.InvalidArgumentError,
      );
    });
  });

  describe('handleSingleWheelAction', () => {
    it('moves cursor, scrolls, and optionally pauses on scroll actions', async () => {
      const driver = createActionsDriver();
      queueResolved(driver.sendCommand, {x: 10, y: 20, width: 800, height: 600});
      await handleSingleWheelAction.call(driver, {
        type: 'scroll',
        origin: 'viewport',
        x: 3,
        y: 4,
        deltaX: 10,
        deltaY: -20,
        duration: 50,
      });

      assertCalledWith(user32.mouseMoveAbsolute, 13, 24, 0, undefined);
      assertCalledWith(user32.mouseScroll, 10, -20);
      assertCalledWith(sleep, 50);
    });

    it('skips sleep on scroll and pause when duration is absent or zero', async () => {
      const driver = createActionsDriver();
      queueResolved(driver.sendCommand, {x: 10, y: 20, width: 800, height: 600});
      await handleSingleWheelAction.call(driver, {
        type: 'scroll',
        origin: 'viewport',
        x: 0,
        y: 0,
        deltaX: 0,
        deltaY: 120,
      });
      await handleSingleWheelAction.call(driver, {type: 'pause', duration: 0});
      assertNotCalled(sleep);
    });

    it('sleeps on wheel pause and rejects unknown wheel action types', async () => {
      const driver = createActionsDriver();
      await handleSingleWheelAction.call(driver, {type: 'pause', duration: 30});
      assertCalledWith(sleep, 30);

      await assert.rejects(handleSingleWheelAction.call(driver, {type: 'pinch'} as any), errors.InvalidArgumentError);
    });
  });

  describe('handleMouseMoveAction', () => {
    it('moves relatively when origin is pointer and forwards smoothPointerMove', async () => {
      const driver = createActionsDriver({smoothPointerMove: 'ease-in-out'});
      await handleMouseMoveAction.call(driver, {
        type: 'pointerMove',
        origin: 'pointer',
        x: 20,
        y: -10,
        duration: 150,
      });
      assertCalledWith(user32.mouseMoveRelative, 20, -10, 150, 'ease-in-out');
    });

    it('moves relative to root rect when origin is viewport or omitted', async () => {
      const driver = createActionsDriver();
      queueResolved(
        driver.sendCommand,
        {x: 100, y: 200, width: 640, height: 480},
        {x: 50, y: 60, width: 640, height: 480},
      );

      await handleMouseMoveAction.call(driver, {type: 'pointerMove', origin: 'viewport', x: 10, y: 20, duration: 0});
      await handleMouseMoveAction.call(driver, {type: 'pointerMove', x: 5, y: 7, duration: 10});

      assertNthCalledWith(user32.mouseMoveAbsolute, 1, 110, 220, 0, undefined);
      assertNthCalledWith(user32.mouseMoveAbsolute, 2, 55, 67, 10, undefined);
    });

    it('moves to element center plus offset and scrolls into view when rect is offscreen (0x7fffffff)', async () => {
      const driver = createActionsDriver();
      queueResolved(driver.sendCommand, {x: 0x7fffffff, y: 0x7fffffff, width: 0, height: 0}, null, {
        x: 100,
        y: 200,
        width: 80,
        height: 40,
      });

      await handleMouseMoveAction.call(driver, {
        type: 'pointerMove',
        origin: {[W3C_ELEMENT_KEY]: 'el-42'},
        x: 5,
        y: -3,
        duration: 20,
      });

      assertNthCalledWith(driver.sendCommand, 1, 'getRect', {elementId: 'el-42'});
      assertNthCalledWith(driver.sendCommand, 2, 'scrollElementIntoView', {elementId: 'el-42'});
      assertNthCalledWith(driver.sendCommand, 3, 'getRect', {elementId: 'el-42'});
      assertCalledWith(user32.mouseMoveAbsolute, 145, 217, 20, undefined);
    });

    it('throws InvalidArgumentError for an invalid move origin', async () => {
      const driver = createActionsDriver();
      await assert.rejects(
        handleMouseMoveAction.call(driver, {type: 'pointerMove', origin: 'screen' as any, x: 0, y: 0}),
        errors.InvalidArgumentError,
      );
    });
  });

  describe('handleKeyAction', () => {
    it('sleeps on pause when duration is provided', async () => {
      const driver = createActionsDriver();
      await handleKeyAction.call(driver, {type: 'pause', duration: 0});
      assertNotCalled(sleep);

      await handleKeyAction.call(driver, {type: 'pause', duration: 60});
      assertCalledWith(sleep, 60);
    });

    it('tracks shift, ctrl, meta, and alt modifier states and releases both left/right variants on keyUp', async () => {
      const driver = createActionsDriver();
      const modifiers: Array<[string, string, 'shift' | 'ctrl' | 'meta' | 'alt']> = [
        [Key.SHIFT, Key.R_SHIFT, 'shift'],
        [Key.CONTROL, Key.R_CONTROL, 'ctrl'],
        [Key.META, Key.R_META, 'meta'],
        [Key.ALT, Key.R_ALT, 'alt'],
      ];

      for (const [left, right, flag] of modifiers) {
        await handleKeyAction.call(driver, {type: 'keyDown', value: right});
        assert.equal(driver.keyboardState[flag], true);
        assertCalledWith(user32.keyDown, right);

        await handleKeyAction.call(driver, {type: 'keyUp', value: left});
        assert.equal(driver.keyboardState[flag], false);
        assertCalledWith(user32.keyUp, left);
        assertCalledWith(user32.keyUp, right);
      }
    });

    it('releases all held modifiers and pressed keys on Key.NULL keyDown, ignoring Key.NULL keyUp', async () => {
      const driver = createActionsDriver();
      await handleKeyAction.call(driver, {type: 'keyDown', value: Key.SHIFT});
      await handleKeyAction.call(driver, {type: 'keyDown', value: Key.CONTROL});
      await handleKeyAction.call(driver, {type: 'keyDown', value: Key.META});
      await handleKeyAction.call(driver, {type: 'keyDown', value: Key.ALT});
      await handleKeyAction.call(driver, {type: 'keyDown', value: 'k'});
      clearCalls(user32.keyUp);

      // keyUp on NULL is a no-op
      await handleKeyAction.call(driver, {type: 'keyUp', value: Key.NULL});
      assertNotCalled(user32.keyUp);
      assert.equal(driver.keyboardState.shift, true);
      assert.equal(driver.keyboardState.pressed.has('k'), true);

      // keyDown on NULL releases everything
      await handleKeyAction.call(driver, {type: 'keyDown', value: Key.NULL});
      assert.equal(driver.keyboardState.shift, false);
      assert.equal(driver.keyboardState.ctrl, false);
      assert.equal(driver.keyboardState.meta, false);
      assert.equal(driver.keyboardState.alt, false);
      assert.equal(driver.keyboardState.pressed.size, 0);
      assertCalledWith(user32.keyUp, Key.SHIFT);
      assertCalledWith(user32.keyUp, Key.CONTROL);
      assertCalledWith(user32.keyUp, Key.META);
      assertCalledWith(user32.keyUp, Key.ALT);
      assertCalledWith(user32.keyUp, 'k');
    });
  });

  describe('releaseActions', () => {
    it('releases all held modifiers, keys, and mouse buttons and clears driver state', async () => {
      const driver = createActionsDriver();
      driver.keyboardState.shift = true;
      driver.keyboardState.ctrl = true;
      driver.keyboardState.meta = true;
      driver.keyboardState.alt = true;
      driver.keyboardState.pressed.add('a');
      driver.keyboardState.pressed.add('b');
      driver.mouseButtonsDown.add(0);
      driver.mouseButtonsDown.add(2);

      await releaseActions.call(driver);

      assert.equal(driver.keyboardState.shift, false);
      assert.equal(driver.keyboardState.ctrl, false);
      assert.equal(driver.keyboardState.meta, false);
      assert.equal(driver.keyboardState.alt, false);
      assert.equal(driver.keyboardState.pressed.size, 0);
      assert.equal(driver.mouseButtonsDown.size, 0);
      // 8 modifier keyUps (4 left + 4 right) + 2 regular keyUps
      assertCalledTimes(user32.keyUp, 10);
      assertCalledWith(user32.mouseUp, 0);
      assertCalledWith(user32.mouseUp, 2);
    });
  });
});
