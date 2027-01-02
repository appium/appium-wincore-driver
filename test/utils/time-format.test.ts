import assert from 'node:assert/strict';
import {describe, it} from 'node:test';

import {momentToDotNetFormat} from '../../lib/utils/time-format.js';

describe('momentToDotNetFormat', () => {
  it('should translate standard date and time tokens', () => {
    assert.equal(momentToDotNetFormat('YYYY-MM-DD HH:mm:ss'), "yyyy'-'MM'-'dd' 'HH':'mm':'ss");
    assert.equal(momentToDotNetFormat('YY/M/D h:m:s A'), "yy'/'M'/'d' 'h':'m':'s' 'tt");
    assert.equal(momentToDotNetFormat('dddd, MMMM D, YYYY'), "dddd', 'MMMM' 'd', 'yyyy");
    assert.equal(momentToDotNetFormat('ddd, MMM D'), "ddd', 'MMM' 'd");
    assert.equal(momentToDotNetFormat('HH:mm:ss.SSS'), "HH':'mm':'ss'.'fff");
    assert.equal(momentToDotNetFormat('HH:mm:ss.SS'), "HH':'mm':'ss'.'ff");
    assert.equal(momentToDotNetFormat('HH:mm:ss.S'), "HH':'mm':'ss'.'f");
  });

  it('should prefix standalone single-letter tokens with % for .NET custom formats', () => {
    assert.equal(momentToDotNetFormat('M'), '%M');
    assert.equal(momentToDotNetFormat('D'), '%d');
    assert.equal(momentToDotNetFormat('H'), '%H');
    assert.equal(momentToDotNetFormat('h'), '%h');
    assert.equal(momentToDotNetFormat('m'), '%m');
    assert.equal(momentToDotNetFormat('s'), '%s');
    assert.equal(momentToDotNetFormat('S'), '%f');
  });

  it('should map both Z and ZZ timezone tokens to zzz', () => {
    assert.equal(momentToDotNetFormat('YYYY-MM-DDTHH:mm:ssZ'), "yyyy'-'MM'-'dd'T'HH':'mm':'sszzz");
    assert.equal(momentToDotNetFormat('YYYY-MM-DDTHH:mm:ssZZ'), "yyyy'-'MM'-'dd'T'HH':'mm':'sszzz");
  });

  it('should quote bracketed literals and escape embedded single quotes', () => {
    assert.equal(momentToDotNetFormat('YYYY [at] HH:mm'), "yyyy' at 'HH':'mm");
    assert.equal(momentToDotNetFormat("[o'clock] HH"), "'o'\\''clock 'HH");
  });

  it('should treat an unclosed bracket as literal text', () => {
    assert.equal(momentToDotNetFormat('[HH'), "'['HH");
  });

  it('should return empty string for empty input', () => {
    assert.equal(momentToDotNetFormat(''), '');
  });
});
