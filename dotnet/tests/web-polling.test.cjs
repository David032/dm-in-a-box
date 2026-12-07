const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

function element() {
    return {
        textContent: '', hidden: false, dataset: {}, children: [],
        append(...items) { this.children.push(...items); },
        replaceChildren(...items) { this.children = items; },
        cloneNode() { return element(); },
        remove() { this.removed = true; }
    };
}

test('polling updates campaign data without replacing in-progress form text', async () => {
    const markup = fs.readFileSync(path.join(__dirname, '../src/DmInABox.Web/Pages/Index.cshtml'), 'utf8');
    const script = markup.match(/<script>([\s\S]*?)<\/script>/)[1];
    const fields = Object.fromEntries(['status', 'response', 'failure'].map(key => [key, element()]));
    const entries = element();
    const details = element();
    details.querySelector = () => entries;
    const card = element();
    card.querySelector = selector => ({
        '[data-status]': fields.status, '[data-response]': fields.response,
        '[data-failure]': fields.failure, '[data-tools]': details, '[data-retry]': null
    })[selector];
    const state = Object.fromEntries(['hit-points', 'encounter', 'inventory', 'facts', 'corrections']
        .map(key => [key, element()]));
    const inputs = { action: { value: 'Unsubmitted action' }, correction: { value: 'Unsubmitted correction' } };
    const token = element();
    token.name = '__RequestVerificationToken';
    token.value = 'test-token';
    token.cloneNode = () => ({ ...token });
    const document = {
        querySelector(selector) {
            if (selector.startsWith('[data-action-id=')) return card;
            if (selector === 'input[name="__RequestVerificationToken"]') return token;
            if (selector === '#content') return inputs.action;
            if (selector === '#value') return inputs.correction;
            return state[selector.slice(6, -1)];
        },
        createElement: element,
        createTextNode: text => ({ textContent: text })
    };
    const snapshot = {
        posts: [{ actionId: '00000000-0000-0000-0000-000000000001', status: 'FAILED',
            response: '<script>response</script>', failureMessage: '<script>failure</script>',
            tools: [{ toolType: 'DICE_ROLL', request: '<script>request</script>', result: '<script>result</script>' }] }],
        character: { hitPoints: 7, inventory: ['<script>item</script>'] },
        encounterState: 'IN_PROGRESS', facts: { '<script>key</script>': '<script>value</script>' },
        corrections: [{ sequence: 1, fieldName: 'hitPoints', oldValue: '10', newValue: '7' }]
    };
    let refresh;
    const context = {
        document, console,
        fetch: async () => ({ ok: true, json: async () => snapshot }),
        window: { setInterval(callback) { refresh = callback; } }
    };
    vm.runInNewContext(script, context);
    await refresh();
    assert.equal(inputs.action.value, 'Unsubmitted action');
    assert.equal(inputs.correction.value, 'Unsubmitted correction');
    assert.equal(fields.response.textContent, '<script>response</script>');
    assert.equal(fields.failure.textContent, '<script>failure</script>');
    assert.equal(entries.children[0].children[2].textContent, '<script>result</script>');
    assert.equal(state.inventory.textContent, '<script>item</script>');
    assert.equal(state.facts.children[0].children[0].textContent, '<script>key</script>');
    assert.equal(card.children[0].children[1].name, '__RequestVerificationToken');
    assert.equal(card.children[0].children[1].value, 'test-token');
    assert.equal(card.children[0].children[2].textContent, 'Retry this action');
});
