import assert from 'node:assert/strict';
import { test } from 'node:test';
import { recentCanaryResults } from '../src/WebConverter/wwwroot/canary-history.mjs';

test('Canary history uses the best published attempt status per workflow run before limiting points', () => {
    const attempts = [
        { id: '32-2', date: '2027-01-03', status: 'red' },
        { id: '32-1', date: '2027-01-03', status: 'yellow' },
        { id: '31-2', date: '2027-01-02', status: 'green' },
        { id: '31-1', date: '2027-01-02', status: 'red' },
        { id: '30-1', date: '2027-01-01', status: 'red' }
    ];
    assert.deepEqual(recentCanaryResults(attempts, 2).map(run => [run.workflowId, run.status]),
        [['31', 'green'], ['32', 'yellow']]);
    assert.deepEqual(recentCanaryResults(attempts).map(run => run.status), ['red', 'green', 'yellow']);
    assert.equal(attempts[0].status, 'red');
});
