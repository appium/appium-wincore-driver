/**
 * Unit tests for lib/commands/find-via.ts
 */
import assert from 'node:assert/strict';
import {describe, it, mock} from 'node:test';

import {W3C_ELEMENT_KEY, errors} from 'appium/driver.js';

import {locateElements} from '../../lib/commands/find-via.js';
import {assertCalledWith} from '../helpers/mock.js';

describe('locateElements', () => {
  it('translates id strategy to numeric RuntimeId property condition', async () => {
    const sendCommand = mock.fn(async () => 'el-1');
    const el = await locateElements('id', '42.100.7', false, undefined, sendCommand);

    assert.deepEqual(el, {[W3C_ELEMENT_KEY]: 'el-1'});
    assertCalledWith(sendCommand, 'findElement', {
      scope: 'descendants',
      condition: {type: 'property', property: 'RuntimeId', value: [42, 100, 7]},
      contextElementId: null,
    });
  });

  it('uses LocalizedControlType for lowercase tag names and ControlType for PascalCase tag names', async () => {
    const sendCommand = mock.fn(async () => 'el-btn');

    await locateElements('tag name', 'button', false, 'ctx-1', sendCommand);
    assertCalledWith(sendCommand, 'findElement', {
      scope: 'descendants',
      condition: {type: 'property', property: 'LocalizedControlType', value: 'button'},
      contextElementId: 'ctx-1',
    });

    await locateElements('tag name', 'Button', false, undefined, sendCommand);
    assertCalledWith(sendCommand, 'findElement', {
      scope: 'descendants',
      condition: {type: 'property', property: 'ControlType', value: 'Button'},
      contextElementId: null,
    });
  });

  it('translates accessibility id, name, and class name strategies to UIA properties', async () => {
    const sendCommand = mock.fn(async () => 'el-x');

    await locateElements('accessibility id', 'SubmitBtn', false, undefined, sendCommand);
    assertCalledWith(sendCommand, 'findElement', {
      scope: 'descendants',
      condition: {type: 'property', property: 'AutomationId', value: 'SubmitBtn'},
      contextElementId: null,
    });

    await locateElements('name', 'Save', false, undefined, sendCommand);
    assertCalledWith(sendCommand, 'findElement', {
      scope: 'descendants',
      condition: {type: 'property', property: 'Name', value: 'Save'},
      contextElementId: null,
    });

    await locateElements('class name', 'TextBox', false, undefined, sendCommand);
    assertCalledWith(sendCommand, 'findElement', {
      scope: 'descendants',
      condition: {type: 'property', property: 'ClassName', value: 'TextBox'},
      contextElementId: null,
    });
  });

  it('parses -windows uiautomation selectors and forwards resulting condition', async () => {
    const sendCommand = mock.fn(async () => ['el-1', 'el-2']);
    const selector =
      "[AndCondition]::new([PropertyCondition]::new([AutomationElement]::NameProperty, 'OK'), [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, [ControlType]::Button))";
    const els = await locateElements('-windows uiautomation', selector, true, 'root', sendCommand);

    assert.deepEqual(els, [{[W3C_ELEMENT_KEY]: 'el-1'}, {[W3C_ELEMENT_KEY]: 'el-2'}]);
    assertCalledWith(sendCommand, 'findElements', {
      scope: 'descendants',
      condition: {
        type: 'and',
        conditions: [
          {type: 'property', property: 'Name', value: 'OK'},
          {type: 'property', property: 'ControlType', value: 'Button'},
        ],
      },
      contextElementId: 'root',
    });
  });

  it('delegates xpath strategy to evaluateXPath for single and multiple queries', async () => {
    const sendSingle = mock.fn(async () => 'el-xp');
    const single = await locateElements('xpath', '//Button[@Name="OK"]', false, 'ctx-2', sendSingle);
    assert.deepEqual(single, {[W3C_ELEMENT_KEY]: 'el-xp'});
    assertCalledWith(sendSingle, 'evaluateXPath', {
      expression: '//Button[@Name="OK"]',
      contextElementId: 'ctx-2',
      multiple: false,
    });

    const sendMulti = mock.fn(async () => ['a', 'b']);
    const multi = await locateElements('xpath', '//Button', true, undefined, sendMulti);
    assert.deepEqual(multi, [{[W3C_ELEMENT_KEY]: 'a'}, {[W3C_ELEMENT_KEY]: 'b'}]);
    assertCalledWith(sendMulti, 'evaluateXPath', {
      expression: '//Button',
      contextElementId: null,
      multiple: true,
    });
  });

  it('throws NoSuchElementError when single find returns null and returns [] when multi find returns null', async () => {
    const sendNull = mock.fn(async () => null);
    await assert.rejects(locateElements('name', 'Missing', false, undefined, sendNull), errors.NoSuchElementError);

    const els = await locateElements('name', 'Missing', true, undefined, sendNull);
    assert.deepEqual(els, []);
  });

  it('throws InvalidArgumentError for unsupported find strategies', async () => {
    const sendCommand = mock.fn(async () => null);
    await assert.rejects(
      locateElements('css selector' as any, '#id', false, undefined, sendCommand),
      errors.InvalidArgumentError,
    );
  });
});
