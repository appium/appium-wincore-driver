import assert from 'node:assert/strict';
import {it} from 'node:test';

import {createCalculatorSession, quitSession, resetCalculator} from './helpers/session.js';

it('reads and finds Calculator history entries by PositionInSet and SizeOfSet', async () => {
  const driver = await createCalculatorSession({'appium:shouldCloseApp': true});
  try {
    await driver.maximizeWindow();
    if (!(await driver.$('~StandardFunctions').isExisting())) {
      await driver.$('~TogglePaneButton').click();
      await driver.$('~Standard').click();
    }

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
    const history = driver.$('~HistoryListView');
    await history.waitForExist({timeout: 10_000});
    await driver.waitUntil(async () => (await history.$$('//ListItem')).length >= 2, {
      timeout: 10_000,
      timeoutMsg: 'Expected two Calculator history entries after 2 + 3 and 3 * 4',
    });

    const entries = await history.$$('//ListItem');
    const size = Number(await entries[0].getAttribute('SizeOfSet'));
    assert.equal(size, entries.length, 'SizeOfSet should match the number of history entries');

    for (const [index, result] of ['12', '5'].entries()) {
      const entry = entries[index];
      assert.match((await entry.getAttribute('Name')) ?? '', new RegExp(`=\\s*${result}$`));
      assert.equal(Number(await entry.getAttribute('PositionInSet')), index + 1);
      assert.equal(Number(await entry.getAttribute('SizeOfSet')), size);

      const selector =
        `[AndCondition]::new(` +
        `[PropertyCondition]::new([AutomationElement]::PositionInSetProperty, ${index + 1}), ` +
        `[PropertyCondition]::new([AutomationElement]::SizeOfSetProperty, ${size}))`;
      const matches = await driver.findElementsFromElement(await history.elementId, '-windows uiautomation', selector);
      assert.equal(matches.length, 1, `Expected one history entry at position ${index + 1} of ${size}`);
      const matchId = matches[0]['element-6066-11e4-a52e-4f735466cecf'];
      assert.equal(await driver.getElementAttribute(matchId, 'RuntimeId'), await entry.getAttribute('RuntimeId'));
    }
  } finally {
    await quitSession(driver);
  }
});
