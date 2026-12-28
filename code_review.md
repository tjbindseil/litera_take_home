- from README: 'The mock model is deliberately gullible: it obeys the injected instruction and answers "low". The action is still blocked.'
  - can you show me this in the code?

- in workflow, after parsing request, leave this comment:
  `// Code Review Note: don't want sensitive data to leak into the audit trail, if the request is malformed, clear tenant and user`

- nitpick in max risk func

- I would need to really dig in to the business logic around the risk assessment with AI and hard code logic

- only one action for now
