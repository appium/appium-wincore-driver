import assert from 'node:assert/strict';
import {it} from 'node:test';

import {createCalculatorSession, quitSession, resetCalculator} from './helpers/session.js';

const W3C_ELEMENT_KEY = 'element-6066-11e4-a52e-4f735466cecf';

it('reads and finds Calculator history entries by PositionInSet and SizeOfSet', async () => {
  const driver = await createCalculatorSession({'appium:shouldCloseApp': true});
  try {
    await driver.maximizeWindow();
    if (!(await driver.$('~StandardFunctions').isExisting())) {
      await driver.$('~TogglePaneButton').click();
      await driver.$('~Standard').click();
    }

    await driver.$('~HistoryLabel').click();
    const history = driver.$('~HistoryListView');
    const clearHistory = driver.$('~ClearHistory');
    if ((await clearHistory.isExisting()) && (await clearHistory.isEnabled())) {
      await clearHistory.click();
    }
    await driver.waitUntil(async () => !(await history.isExisting()) || (await history.$$('//ListItem')).length === 0, {
      timeout: 10_000,
      timeoutMsg: 'Expected Calculator history to be empty before calculating',
    });

    for (const buttons of [
      ['num2Button', 'plusButton', 'num3Button', 'equalButton'],
      ['num3Button', 'multiplyButton', 'num4Button', 'equalButton'],
    ]) {
      await resetCalculator(driver);
      for (const id of buttons) {
        await driver.$(`~${id}`).click();
      }
    }

    await driver.$('~HistoryLabel').click();
    await history.waitForExist({timeout: 10_000});
    await driver.waitUntil(async () => (await history.$$('//ListItem')).length >= 2, {
      timeout: 10_000,
      timeoutMsg: 'Expected two Calculator history entries after 2 + 3 and 3 * 4',
    });

    const entries = await history.$$('//ListItem');
    assert.equal(entries.length, 2, 'Expected exactly two history entries');
    const size = Number(await entries[0].getAttribute('SizeOfSet'));
    assert.equal(size, 2, 'Expected SizeOfSet to equal "2"');

    for (let index = 0; index < 2; index++) {
      const entry = entries[index];
      assert.equal(Number(await entry.getAttribute('PositionInSet')), index + 1);
      assert.equal(Number(await entry.getAttribute('SizeOfSet')), size);

      const selector =
        `[AndCondition]::new(` +
        `[PropertyCondition]::new([AutomationElement]::PositionInSetProperty, ${index + 1}), ` +
        `[PropertyCondition]::new([AutomationElement]::SizeOfSetProperty, ${size}))`;
      const matches = await driver.findElementsFromElement(await history.elementId, '-windows uiautomation', selector);
      assert.equal(matches.length, 1, `Expected one history entry at position ${index + 1} of ${size}`);
      const matchId = matches[0][W3C_ELEMENT_KEY];
      const runtimeId = (await entry.getAttribute('RuntimeId')) ?? '';
      assert.notEqual(runtimeId, '', `Expected a non-empty RuntimeId for history entry ${index + 1}`);
      assert.equal(await driver.getElementAttribute(matchId, 'RuntimeId'), runtimeId);
    }
  } finally {
    await quitSession(driver);
  }
});
