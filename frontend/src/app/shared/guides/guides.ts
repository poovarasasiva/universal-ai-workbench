import { Guide } from './guide.model';

/**
 * The walkthroughs, as data: each step is a miniature of the real screen with timed actions.
 * Adding one is an entry here plus `guide="key"` on the page header; no component changes.
 */
export const GUIDES = {
  chat: {
    title: 'How Chat works',
    screen: 'chat',
    solves: 'Get answers about orders, customers and incidents without writing a query.',
    canDo: [
      'Ask in plain English; the assistant picks the tool it needs',
      'See exactly which capability ran behind every answer',
      'Stop a slow answer at any time and keep what already arrived',
      'Ask follow-up questions in the same thread',
    ],
    steps: [
      {
        title: 'Ask a question',
        caption: 'Start from a card, or type it the way you would say it to a colleague.',
        blocks: [
          {
            kind: 'row',
            items: [
              { text: 'Track an order', icon: 'lookup', tap: 1100 },
              { text: 'Meet a customer', icon: 'users' },
            ],
          },
          {
            kind: 'input',
            at: 1300,
            text: 'What is the status of order ORD-1001?',
            send: { text: 'Send', icon: 'arrowUp', tone: 'accent', tap: 3500 },
          },
          { kind: 'bubble', at: 3800, mine: true, text: 'What is the status of order ORD-1001?' },
        ],
      },
      {
        title: 'Watch it work',
        caption: 'Every stage is listed up front and ticked only when it really happens.',
        blocks: [
          { kind: 'bubble', mine: true, text: 'What is the status of order ORD-1001?' },
          {
            kind: 'checks',
            at: 500,
            items: ['Check the request', 'Choose tools', 'Run get order status', 'Write the answer'],
          },
        ],
      },
      {
        title: 'Check the evidence',
        caption: 'Open the details under an answer to see the tool, its input and its output.',
        blocks: [
          { kind: 'bubble', text: 'ORD-1001 was delivered on 8 December by DHL.' },
          {
            kind: 'row',
            at: 700,
            items: [
              { text: 'get_order_status', icon: 'capability', tone: 'accent' },
              { text: '48s', icon: 'pending' },
              { text: 'Details', icon: 'chevronDown', tap: 1900 },
            ],
          },
          {
            kind: 'card',
            at: 2100,
            item: {
              text: 'get_order_status · succeeded',
              sub: 'Input orderCode ORD-1001 → Output: Delivered',
              icon: 'verified',
              tone: 'success',
            },
          },
        ],
      },
    ],
  },
  knowledge: {
    title: 'How Knowledge works',
    screen: 'knowledge',
    solves: 'Answer questions from your own documents, with the passage and version it came from.',
    canDo: [
      'Upload txt, md, csv, json, pdf or docx files',
      'Re-upload a file to create a new version; old versions stop being cited',
      'Ask a question and read the sources behind the answer',
      'Get an honest "nothing matched" instead of a guess',
    ],
    steps: [
      {
        title: 'Add a document',
        caption: 'Use Add document, then drop a file or paste text.',
        blocks: [
          { kind: 'row', items: [{ text: 'Add document', icon: 'add', tone: 'accent', tap: 1000 }] },
          { kind: 'card', at: 1300, item: { text: 'refund-policy.pdf', sub: 'Dropped into the upload area', icon: 'document' } },
          { kind: 'meter', at: 2000, text: 'Extracting and indexing', percent: 100 },
          { kind: 'card', at: 3800, item: { text: 'Indexed as version 1 · Active', icon: 'verified', tone: 'success' } },
        ],
      },
      {
        title: 'Ask about it',
        caption: 'Only passages above the relevance threshold are given to the model.',
        blocks: [
          {
            kind: 'input',
            text: 'How long do refunds take?',
            send: { text: 'Ask', icon: 'search', tone: 'accent', tap: 2200 },
          },
          { kind: 'checks', at: 2500, items: ['Searching', 'Reading', 'Writing'] },
        ],
      },
      {
        title: 'Verify the source',
        caption: 'Click a citation to open the passage, with the matching words highlighted.',
        blocks: [
          { kind: 'bubble', text: 'Refunds are processed within 5 business days [1].' },
          { kind: 'row', at: 700, items: [{ text: '[1] refund-policy.pdf · v1', icon: 'document', tone: 'accent', tap: 1900 }] },
          {
            kind: 'card',
            at: 2100,
            item: { text: 'Retrieved passage 1', sub: '“…refunds are processed within 5 business days…”', icon: 'document' },
          },
        ],
      },
    ],
  },
  workflows: {
    title: 'How Workflows work',
    screen: 'workflows',
    solves: 'Hand a multi-step job to an agent that keeps working after you close the tab.',
    canDo: [
      'Pick the agent built for the job and describe the goal',
      'Follow every step the run takes, live',
      'Cancel a run that is going the wrong way',
      'Let high-risk steps wait for a person to approve them',
    ],
    steps: [
      {
        title: 'Choose an agent',
        caption: 'The list on the left says what each agent solves.',
        blocks: [
          {
            kind: 'columns',
            columns: [
              {
                title: 'Agents',
                items: [
                  { text: 'Choose for me', icon: 'agent' },
                  { text: 'Order status', icon: 'lookup' },
                  { text: 'Incident investigation', icon: 'search', tap: 1500 },
                  { text: 'Deep research', icon: 'research' },
                ],
              },
              {
                title: 'Incident investigation',
                tone: 'accent',
                items: [
                  { text: 'How it works', icon: 'chevronRight' },
                  { text: 'Example', icon: 'chevronRight' },
                  { text: 'Tools: search_incidents', icon: 'capability' },
                ],
              },
            ],
          },
        ],
      },
      {
        title: 'Describe the goal',
        caption: 'One or two sentences is enough. Or start from an example.',
        blocks: [
          { kind: 'card', item: { text: 'Incident investigation', icon: 'search', tone: 'accent' } },
          {
            kind: 'input',
            at: 400,
            text: 'Why did checkout error rates spike yesterday?',
            send: { text: 'Start run', icon: 'launch', tone: 'accent', tap: 3000 },
          },
        ],
      },
      {
        title: 'Follow the run',
        caption: 'Steps fill in as they happen. You can leave; the run carries on.',
        blocks: [
          {
            kind: 'row',
            items: [
              { text: 'Running', icon: 'running', tone: 'accent' },
              { text: 'Cancel run', icon: 'close', tone: 'danger' },
            ],
          },
          { kind: 'checks', at: 400, items: ['Plan the investigation', 'Search incidents', 'Write findings'] },
          { kind: 'card', at: 4000, item: { text: 'Completed', icon: 'succeeded', tone: 'success' } },
        ],
      },
    ],
  },
  approvals: {
    title: 'How Approvals work',
    screen: 'approvals',
    solves: 'Nothing destructive happens until a person has seen exactly what will run and agreed.',
    canDo: [
      'Read in plain words what happens if you say yes or no',
      'Open the technical values, and correct them first if needed',
      'Every decision and note is written to the audit trail',
    ],
    steps: [
      {
        title: 'A run pauses',
        caption: 'A high-risk action stops before changing anything, and asks you.',
        blocks: [
          { kind: 'card', item: { text: 'Cancel order ORD-1002?', sub: 'Requested by alice · High risk', icon: 'risk', tone: 'warning' } },
          { kind: 'card', at: 600, item: { text: 'If you approve', sub: 'The order is cancelled and will not be fulfilled.' } },
          { kind: 'card', at: 1100, item: { text: 'If you reject', sub: 'The order stays as it is, and the run stops.' } },
          { kind: 'row', at: 1600, items: [{ text: 'Technical details', icon: 'chevronRight', tap: 2600 }] },
          { kind: 'card', at: 2800, item: { text: '{ "orderCode": "ORD-1002" }', icon: 'code' } },
        ],
      },
      {
        title: 'You decide',
        caption: 'The approval covers those exact values and nothing else.',
        blocks: [
          { kind: 'card', item: { text: 'Cancel order ORD-1002?', icon: 'risk', tone: 'warning' } },
          { kind: 'input', at: 300, text: 'Customer asked to cancel' },
          {
            kind: 'row',
            at: 600,
            items: [
              { text: 'Yes, cancel the order', icon: 'check', tone: 'success', tap: 2800 },
              { text: 'No, keep the order', icon: 'close', tone: 'danger' },
            ],
          },
          { kind: 'card', at: 3100, item: { text: 'Approved and saved to the audit trail', icon: 'verified', tone: 'success' } },
        ],
      },
    ],
  },
  capabilities: {
    title: 'How Capabilities work',
    screen: 'capabilities',
    solves: 'See who can ask the assistant to do what, and take access away where you need to.',
    canDo: [
      'View the tools as any role: what it can do, what needs approval, what it cannot',
      'Compare every role side by side',
      'Admins: turn a tool off, remove a role from it, or add a rule',
    ],
    steps: [
      {
        title: 'Choose a role',
        caption: 'The three columns answer for that person.',
        blocks: [
          {
            kind: 'row',
            items: [
              { text: 'Viewer' },
              { text: 'Support' },
              { text: 'Analyst', icon: 'user', tone: 'accent', tap: 1100 },
              { text: 'Admin' },
            ],
          },
          {
            kind: 'columns',
            at: 1400,
            columns: [
              { title: 'Can do', tone: 'success', items: [{ text: 'Get order status' }, { text: 'Search incidents' }] },
              { title: 'Needs approval', tone: 'warning', items: [] },
              { title: 'Cannot do', tone: 'danger', items: [{ text: 'Cancel order', icon: 'lock' }] },
            ],
          },
        ],
      },
      {
        title: 'Open a tool',
        caption: 'A side panel shows who may use it. You can only take access away.',
        blocks: [
          {
            kind: 'columns',
            columns: [
              { title: 'Can do', tone: 'success', items: [{ text: 'Get order status', tap: 900 }, { text: 'Search incidents' }] },
              { title: 'Cannot do', tone: 'danger', items: [{ text: 'Cancel order', icon: 'lock' }] },
            ],
          },
          {
            kind: 'panel',
            at: 1100,
            title: 'Get order status',
            items: [
              { text: 'Turned on', icon: 'check', tone: 'success' },
              { text: 'Admin · Always', icon: 'lock' },
              { text: 'Support · may use it', icon: 'check', tone: 'success', tap: 2600 },
              { text: '+ Add a rule' },
            ],
          },
        ],
      },
      {
        title: 'Saved at once',
        caption: 'The change applies from the next request. Admins are never locked out.',
        blocks: [
          { kind: 'card', item: { text: 'Get order status', icon: 'capability' } },
          { kind: 'card', at: 500, item: { text: 'Support: removed by an admin', icon: 'denied', tone: 'danger' } },
          { kind: 'card', at: 1300, item: { text: 'Saved. It applies from the next request.', icon: 'verified', tone: 'success' } },
          { kind: 'row', at: 2100, items: [{ text: 'Compare all roles', icon: 'users', tap: 3100 }] },
        ],
      },
    ],
  },
  usage: {
    title: 'How Usage works',
    screen: 'chart',
    solves: 'Know what today has used and cost before a limit stops the work.',
    canDo: [
      'Track tokens used today against the limit',
      'See tenant and personal spend',
      'See recent activity by capability and outcome',
    ],
    steps: [
      {
        title: 'Read the summary',
        caption: 'The same numbers the quota guard enforces. They reset at midnight UTC.',
        blocks: [
          {
            kind: 'row',
            items: [
              { text: '24 hours', tone: 'accent' },
              { text: '14 days', tap: 2400 },
            ],
          },
          { kind: 'meter', at: 300, text: 'Tokens used today', percent: 38 },
          { kind: 'row', at: 900, items: [{ text: 'Spend', icon: 'coins' }, { text: 'Success rate', icon: 'gauge' }] },
          { kind: 'bars', at: 2600, values: [35, 55, 30, 70, 50, 85, 60, 40, 75, 65] },
        ],
      },
      {
        title: 'See what ran',
        caption: 'The chart shows outcomes over time; the tables show who did what.',
        blocks: [
          { kind: 'bars', values: [40, 25, 60, 45, 80, 55, 35, 90, 50, 70] },
          {
            kind: 'columns',
            at: 700,
            columns: [
              { title: 'Capabilities', items: [{ text: 'get_order_status · 12', tap: 2000 }, { text: 'search_incidents · 5' }] },
              { title: 'Recent activity', items: [{ text: 'alice · succeeded', tone: 'success' }, { text: 'tom · denied', tone: 'danger' }] },
            ],
          },
        ],
      },
    ],
  },
} satisfies Record<string, Guide>;

export type GuideKey = keyof typeof GUIDES;
