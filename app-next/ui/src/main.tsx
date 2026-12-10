import { render } from 'preact';
import { App } from './shell/App';
import { loadTheme } from './shell/theme';
import './styles/tokens.css';
import './styles/base.css';
import './styles/shell.css';
import './styles/controls.css';
import './styles/list.css';

void loadTheme();
render(<App />, document.getElementById('root')!);
