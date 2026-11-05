import themeCss from '@kavanii/shared/theme.widget.css?inline';
import { render } from 'preact';
import { useRef, useState } from 'preact/hooks';
import widgetCss from './widget.css?inline';

const strings = {
  open: 'Chat with us',
  title: 'Messages',
  close: 'Close chat',
  placeholder: 'Messaging arrives in a later module.',
};

function Widget() {
  const [open, setOpen] = useState(false);
  const launcher = useRef<HTMLButtonElement>(null);

  const close = () => {
    setOpen(false);
    // Focus returns to where the user was, once the launcher is back.
    queueMicrotask(() => launcher.current?.focus());
  };

  return (
    <>
      {open && (
        // eslint-disable-next-line jsx-a11y/no-noninteractive-element-interactions -- Escape closes the panel from any control inside it.
        <section
          class="panel"
          aria-labelledby="kv-title"
          onKeyDown={(event) => {
            if (event.key === 'Escape') close();
          }}
        >
          <div class="panel-header">
            <h2 id="kv-title" class="panel-title">
              {strings.title}
            </h2>
            <button type="button" class="close" onClick={close}>
              {strings.close}
            </button>
          </div>
          <p class="panel-body">{strings.placeholder}</p>
        </section>
      )}
      <div style={{ textAlign: 'right' }}>
        <button
          ref={launcher}
          type="button"
          class="launcher"
          aria-expanded={open}
          onClick={() => (open ? close() : setOpen(true))}
        >
          {strings.open}
        </button>
      </div>
    </>
  );
}

const host = document.createElement('kavanii-messenger');
// Shadow DOM keeps the widget and the host website from restyling each other.
const shadow = host.attachShadow({ mode: 'open' });
const style = document.createElement('style');
style.textContent = themeCss + widgetCss;
const mount = document.createElement('div');
shadow.append(style, mount);
document.body.append(host);
render(<Widget />, mount);
